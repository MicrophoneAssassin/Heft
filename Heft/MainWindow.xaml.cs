using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Heft.Core;
using Heft.UI;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace Heft;

public partial class MainWindow : Window
{
    readonly FastScan _fast = new();
    readonly RowList _folders = [];
    readonly HashSet<int> _open = [];
    readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(180) };
    FileTree? _tree;
    int _scope;                       // the folder everything on screen is about
    int[] _picked = [];
    List<Duplicates.Group> _copies = [];
    CancellationTokenSource? _work;
    SortBy _sort = SortBy.Disk;
    bool _down = true, _quiet;
    int _filesVersion;
    Action? _onConfirm;

    public MainWindow(string? folder, int screen, bool background)
    {
        InitializeComponent();
        ShowActivated = !background;
        SourceInitialized += (_, _) => { PaintTitleBar(); if (screen > 0) MoveTo(screen); };
        Dress();
        Theme.Changed += () => { PaintTitleBar(); Dress(); BuildLegend(); ApplyHighlight(); if (_tree != null) RefreshList(); };
        FolderList.ItemsSource = _folders;
        CopyList.Resources.Add(new DataTemplateKey(typeof(Row)), FindResource("FileRow"));
        foreach (var list in new[] { FolderList, FileList, CopyList })
        {
            list.SelectionChanged += (_, _) => { if (!_quiet) Pick(list.SelectedItems.OfType<Row>().Select(r => r.Node).ToArray()); };
            list.MouseDoubleClick += (_, _) => { if (list.SelectedItem is Row r) { if (r.IsFolder) Enter(r.Node); else Reveal(r.Node); } };
            list.PreviewMouseRightButtonUp += (_, e) => { if (list.SelectedItem is Row) { ShowMenu(); e.Handled = true; } };
            // Selecting a million rows one by one would hang the window.
            list.PreviewKeyDown += (_, e) => { if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control && list.Items.Count > 5000) e.Handled = true; };
        }
        FolderList.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is TextBlock { Tag: "arrow", DataContext: Row r }) { Toggle(r.Node); e.Handled = true; }
        };
        TypeList.SelectionChanged += (_, _) => HighlightTypes();
        TypeList.MouseDoubleClick += (_, _) => { if (TypeList.SelectedItem is TypeRow { Ext: not "" } t) SearchBox.Text = "*." + t.Ext; };
        Map.Picked += n => { Reveal(n); };
        Map.Entered += Enter;
        Map.MenuWanted += _ => ShowMenu();
        _typing.Tick += (_, _) => { _typing.Stop(); if (SearchBox.Text != "" && FilesTab.IsChecked != true) FilesTab.IsChecked = true; else RefreshList(); };
        PreviewKeyDown += Keys;
        PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.XButton1) { Up(); e.Handled = true; } };
        DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None; e.Handled = true; };
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } d && Directory.Exists(d[0])) Scan(d[0], false); };
        Closed += (_, _) => { _work?.Cancel(); _fast.Dispose(); };
        BuildLegend();
        ListDrives();
        Loaded += (_, _) => { if (folder != null) Scan(folder, false); };
    }

    // ---- window ----

    void PaintTitleBar()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == 0) return;
        int dark = Theme.Dark || Theme.Fleece ? 1 : 0, bg = BgrOf("Cap"); // the fleece title bar is purple either way
        Native.DwmSetWindowAttribute(h, 20, ref dark, 4);
        Native.DwmSetWindowAttribute(h, 35, ref bg, 4);
    }

    void Dress() => ZipColumn.Width = new GridLength(Theme.Fleece ? Zip.Wide : 10);

    void ShowLooks(object sender, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        foreach (var look in Theme.Looks)
        {
            var i = new MenuItem { Header = look, IsCheckable = true, IsChecked = look == Theme.Look };
            i.Click += (_, _) => Theme.Choose(look);
            m.Items.Add(i);
        }
        m.IsOpen = true;
    }

    static int BgrOf(string key) { uint c = Theme.Value(key); return (int)((c & 255) << 16 | (c & 0xFF00) | c >> 16); }

    static List<Native.Rect> Screens()
    {
        var areas = new List<Native.Rect>();
        Native.EnumDisplayMonitors(0, 0, (m, _, _, _) =>
        {
            var i = new Native.MonitorInfo { Size = 40 };
            if (Native.GetMonitorInfo(m, ref i)) { if ((i.Flags & 1) != 0) areas.Insert(0, i.Work); else areas.Add(i.Work); }
            return true;
        }, 0);
        return areas;
    }

    void MoveTo(int screen)
    {
        var areas = Screens();
        if (screen > areas.Count) return;
        var a = areas[screen - 1];
        int w = Math.Min(1500, a.R - a.L - 40), h = Math.Min(900, a.B - a.T - 20);
        WindowStartupLocation = WindowStartupLocation.Manual;
        Native.SetWindowPos(new WindowInteropHelper(this).Handle, 0, a.L + (a.R - a.L - w) / 2, a.T + (a.B - a.T - h) / 2, w, h, 0x14);
    }

    /// <summary>Creates the window hidden and reports whether it landed wholly on the given screen (1 is the main one).</summary>
    public bool PlacedOn(int screen)
    {
        var h = new WindowInteropHelper(this).EnsureHandle();
        var areas = Screens();
        if (screen > areas.Count || !Native.GetWindowRect(h, out var r)) return false;
        var a = areas[screen - 1];
        return r.L >= a.L && r.R <= a.R && r.T >= a.T && r.B <= a.B;
    }

    void Keys(object sender, KeyEventArgs e)
    {
        if (Ask.Visibility == Visibility.Visible) { if (e.Key == Key.Escape) { AskCancel(this, e); e.Handled = true; } return; }
        if (Busy.Visibility == Visibility.Visible) { if (e.Key == Key.Escape) CancelWork(this, e); return; }
        if (_tree == null || Results.Visibility != Visibility.Visible) return;
        bool typing = SearchBox.IsKeyboardFocusWithin;
        e.Handled = true;
        if (e.Key == Key.F5) Rescan(this, e);
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); }
        else if (typing && e.Key == Key.Escape) SearchBox.Text = "";
        else if (typing) e.Handled = false;
        else if (e.Key == Key.Back) Up();
        else if (e.Key == Key.Delete && RecycleButton.IsVisible && RecycleButton.IsEnabled) RecycleSelected(this, e);
        else if (FolderList.IsKeyboardFocusWithin && FolderList.SelectedItem is Row { IsFolder: true } r && (e.Key == Key.Right && !r.Open || e.Key == Key.Left && r.Open)) Toggle(r.Node);
        else if (FolderList.IsKeyboardFocusWithin && e.Key == Key.Enter && FolderList.SelectedItem is Row { IsFolder: true } f) Enter(f.Node);
        else e.Handled = false;
    }

    // ---- choosing and scanning ----

    void ListDrives()
    {
        Drives.Children.Clear();
        foreach (var d in DriveInfo.GetDrives())
        {
            long total, free; string label;
            try { if (!d.IsReady) continue; (total, free, label) = (d.TotalSize, d.AvailableFreeSpace, d.VolumeLabel); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            string root = d.Name;
            var bar = UsageBar(total, free);
            bar.Margin = new Thickness(0, 9, 0, 0);
            var words = new DockPanel();
            var room = new TextBlock { Text = $"{Format.Bytes(free)} free of {Format.Bytes(total)}", FontSize = 14 };
            room.SetResourceReference(TextBlock.ForegroundProperty, "Soft");
            DockPanel.SetDock(room, Dock.Right);
            words.Children.Add(room);
            words.Children.Add(new TextBlock { Text = root.TrimEnd('\\') + (label == "" ? "" : "  " + label), FontSize = 16, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var b = new Button { Style = (Style)FindResource("SoftButton"), Height = double.NaN, Padding = new Thickness(20, 15, 20, 18), Margin = new Thickness(0, 0, 0, 8), HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = new StackPanel { Children = { words, bar } } };
            b.SetResourceReference(BackgroundProperty, "Panel");
            AutomationProperties.SetName(b, $"Scan {root}");
            b.Click += (_, _) => Scan(root, false);
            Drives.Children.Add(b);
        }
    }

    /// <summary>A bar filled as far as the drive is.</summary>
    static Grid UsageBar(long total, long free)
    {
        double used = total > 0 ? (double)(total - free) / total : 0;
        var bar = new Grid { Height = 12 };
        bar.ColumnDefinitions.Add(new() { Width = new GridLength(used, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new() { Width = new GridLength(1 - used, GridUnitType.Star) });
        var track = Block("Track", 4); Grid.SetColumnSpan(track, 2);
        bar.Children.Add(track); bar.Children.Add(Block("Ink", 4));
        return bar;
    }

    static Border Block(string key, double radius)
    {
        var b = new Border { CornerRadius = new CornerRadius(radius) };
        b.SetResourceReference(Border.BackgroundProperty, key);
        return b;
    }

    void ShowHome(object s, RoutedEventArgs e) { ListDrives(); HomeError.Text = ""; Home.Visibility = Visibility.Visible; Results.Visibility = Visibility.Collapsed; }

    void ChooseFolder(object s, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Title = "Choose a folder to scan" };
        if (d.ShowDialog(this) == true) Scan(d.FolderName, false);
    }

    void Rescan(object s, RoutedEventArgs e) { if (_tree != null) Scan(_tree.RootPath, _tree.UsedFastScan); }
    void AdminScan(object s, RoutedEventArgs e) { if (_tree != null) Scan(_tree.RootPath, true); }

    async void Scan(string root, bool asAdmin)
    {
        if (_work != null) return;
        var work = _work = new CancellationTokenSource();
        Say("");
        long used = 0;
        bool drive = Path.GetPathRoot(root) == root && root.Length == 3;
        if (drive) try { var i = new DriveInfo(root); used = i.TotalSize - i.TotalFreeSpace; } catch (IOException) { }
        ShowBusy($"Scanning {root}", asAdmin ? "Waiting for permission" : "");
        try
        {
            long shown = 0;
            FileTree tree;
            if (asAdmin && drive)
                tree = await _fast.ScanAsync(root[0], p => Dispatcher.BeginInvoke(() => ShowProgress(p, "Reading the drive's file table")), work.Token);
            else
                tree = await Task.Run(() => WalkScanner.Scan(root, (files, bytes) =>
                {
                    long now = Environment.TickCount64, last = Interlocked.Read(ref shown);
                    if (now - last < 80 || Interlocked.CompareExchange(ref shown, now, last) != last) return;
                    Dispatcher.BeginInvoke(() => ShowProgress(used > 0 ? Math.Min(1, (double)bytes / used) : 0, $"{files:N0} files, {Format.Bytes(bytes)}"));
                }, work.Token));
            await Task.Run(tree.Finish);
            Open(tree);
        }
        catch (OperationCanceledException) { }
        catch (FastScan.DeclinedException) { Say("Permission wasn't given, so this is still the standard scan."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or AggregateException or InvalidDataException) { Say("The scan stopped: " + (e.InnerException ?? e).Message); }
        finally { _work = null; Busy.Visibility = Visibility.Collapsed; }
    }

    void ShowBusy(string title, string text) { BusyTitle.Text = title; ShowProgress(0, text); Busy.Visibility = Visibility.Visible; }
    void ShowProgress(double part, string text) { BusyBar.Width = 420 * part; BusyText.Text = text; }
    void CancelWork(object s, RoutedEventArgs e) => _work?.Cancel();
    void Say(string message) { HomeError.Text = message; if (message != "" && _tree != null) { PickName.Text = message; PickInfo.Text = ""; } }

    void Open(FileTree tree)
    {
        string? keep = _tree != null && _tree.RootPath == tree.RootPath ? _tree.PathOf(_scope) : null;
        _tree = tree;
        _open.Clear();
        _open.Add(0);
        _copies = [];
        _picked = [];
        Title = $"{tree.RootPath} - Heft";
        Home.Visibility = Visibility.Collapsed;
        Results.Visibility = Visibility.Visible;
        FoldersTab.IsChecked = true;
        SearchBox.Text = "";
        SetScope(keep == null ? 0 : Find(keep));
        Pick([]);
    }

    int Find(string path)
    {
        // After a rescan, return to the same folder, or the closest one that still exists.
        int n = 0;
        foreach (var part in path[_tree!.RootPath.TrimEnd('\\').Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            int next = -1;
            foreach (int c in _tree.Children(n)) if (_tree.IsFolder(c) && _tree.NameSpan(c).Equals(part, StringComparison.OrdinalIgnoreCase)) { next = c; break; }
            if (next < 0) break;
            n = next;
        }
        return n;
    }

    // ---- where we are ----

    void Enter(int n) { if (_tree != null && _tree.IsFolder(n) && !_tree.Is(n, NodeFlags.Deleted)) SetScope(n); }
    void Up() { if (_tree != null && _scope != 0) { int was = _scope; SetScope(_tree.Parent[_scope]); Reveal(was); } }
    void EnterSelected(object s, RoutedEventArgs e) { if (_picked.Length == 1) Enter(_picked[0]); }

    void SetScope(int n)
    {
        _scope = n;
        _open.Add(n);
        _copies = [];
        Crumbs.Children.Clear();
        var chain = new List<int>();
        for (int i = n; ; i = _tree!.Parent[i]) { chain.Insert(0, i); if (i == 0) break; }
        foreach (int c in chain)
        {
            if (c != 0) { var sep = new TextBlock { Text = "\uE76C", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 8, VerticalAlignment = VerticalAlignment.Center }; sep.SetResourceReference(TextBlock.ForegroundProperty, "Soft"); Crumbs.Children.Add(sep); }
            var b = new Button { Style = (Style)FindResource("Quiet"), Padding = new Thickness(8, 0, 8, 0), Content = new TextBlock { Text = _tree!.Name(c), FontWeight = c == n ? FontWeights.SemiBold : FontWeights.Normal } };
            int target = c;
            b.Click += (_, _) => SetScope(target);
            Crumbs.Children.Add(b);
        }
        Dispatcher.BeginInvoke(CrumbScroll.ScrollToRightEnd, DispatcherPriority.Loaded);
        ApplyHighlight();
        Map.Show(_tree, n);
        RefreshList();
    }

    // ---- lists ----

    ListBox Current => FilesTab.IsChecked == true ? FileList : TypesTab.IsChecked == true ? TypeList : CopiesTab.IsChecked == true ? CopyList : FolderList;

    void TabChanged(object s, RoutedEventArgs e)
    {
        if (!IsInitialized || _tree == null) return;
        if (TypesTab.IsChecked != true) TypeList.SelectedItem = null;
        if (_sort is SortBy.Files && FoldersTab.IsChecked != true) (_sort, _down) = (SortBy.Disk, true);
        // Never leave something selected for recycling that the new list doesn't show.
        if (Current == FolderList && _picked.Length == 1) Reveal(_picked[0]); else Pick([]);
        RefreshList();
    }

    void RefreshList()
    {
        if (_tree == null) return;
        var now = Current;
        foreach (var l in new[] { FolderList, FileList, TypeList, CopyList }) l.Visibility = l == now ? Visibility.Visible : Visibility.Collapsed;
        CopiesButton.Visibility = CopiesMin.Visibility = now == CopyList ? Visibility.Visible : Visibility.Collapsed;
        InfoBar.Visibility = now == FolderList ? Visibility.Collapsed : Visibility.Visible;
        BuildHeads();
        if (now == FolderList) FillFolders();
        else if (now == FileList) FillFiles();
        else if (now == TypeList) FillTypes();
        else FillCopies();
    }

    void BuildHeads()
    {
        Heads.Children.Clear();
        Heads.ColumnDefinitions.Clear();
        void Col(GridLength w, string? text, SortBy? by, bool right)
        {
            int i = Heads.ColumnDefinitions.Count;
            Heads.ColumnDefinitions.Add(new() { Width = w });
            if (text == null) return;
            FrameworkElement h;
            if (by is { } key)
            {
                var b = new Button { Style = (Style)FindResource("Head"), Content = text + (_sort == key ? _down ? "  \u2193" : "  \u2191" : ""), HorizontalContentAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left };
                b.Click += (_, _) => { _down = _sort == key ? !_down : key != SortBy.Name; _sort = key; RefreshList(); };
                h = b;
            }
            else
            {
                h = new TextBlock { Text = text, FontSize = 12, TextAlignment = right ? TextAlignment.Right : TextAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0, 6, 0, 6) };
                h.SetResourceReference(TextBlock.ForegroundProperty, "Soft");
            }
            Grid.SetColumn(h, i);
            Heads.Children.Add(h);
        }
        GridLength star = new(1, GridUnitType.Star);
        if (Current == FolderList) { Col(star, "Name", SortBy.Name, false); Col(new(124), "   Share of folder", null, false); Col(new(76), "On disk", SortBy.Disk, true); Col(new(80), "Files", SortBy.Files, true); Col(new(92), "Modified", SortBy.Modified, true); }
        else if (Current == FileList) { Col(new(1.1, GridUnitType.Star), "Name", SortBy.Name, false); Col(star, "    Folder", null, false); Col(new(76), "On disk", SortBy.Disk, true); Col(new(92), "Modified", SortBy.Modified, true); }
        else if (Current == TypeList) { Col(star, "Type", null, false); Col(star, "Kind", null, false); Col(new(124), "   Share", null, false); Col(new(76), "On disk", null, true); Col(new(80), "Files", null, true); }
        else if (_copies.Count > 0) { Col(new(1.1, GridUnitType.Star), "Name", null, false); Col(star, "    Folder", null, false); Col(new(76), "On disk", null, true); Col(new(92), "Modified", null, true); }
    }

    void Swap(Action change)
    {
        // Refilling a list clears its selection; that isn't the user letting go of it.
        _quiet = true;
        try { change(); } finally { _quiet = false; }
    }

    void FillFolders()
    {
        var order = _sort == SortBy.Disk && _down ? null : _tree!.Comparer(_sort, _down);
        _folders.Clear();
        void Add(int n, int depth)
        {
            bool open = _open.Contains(n);
            _folders.Add(new Row(_tree!, n) { Depth = depth, Open = open });
            if (!open) return;
            var kids = _tree!.Children(n).ToArray();
            if (order != null) Array.Sort(kids, order);
            foreach (int k in kids) if (!_tree.Is(k, NodeFlags.Deleted)) Add(k, depth + 1);
        }
        Add(_scope, 0);
        bool focused = FolderList.IsKeyboardFocusWithin;
        Swap(() =>
        {
            _folders.Changed();
            foreach (int n in _picked) { var r = new Row(_tree!, n); if (_folders.Contains(r)) FolderList.SelectedItems.Add(_folders[_folders.IndexOf(r)]); }
        });
        if (focused) Dispatcher.BeginInvoke(() => (FolderList.ItemContainerGenerator.ContainerFromItem(FolderList.SelectedItem) as ListBoxItem ?? (UIElement)FolderList).Focus(), DispatcherPriority.Loaded);
    }

    void Toggle(int n) { if (!_open.Remove(n)) _open.Add(n); FillFolders(); }

    async void FillFiles()
    {
        int version = ++_filesVersion, scope = _scope;
        if (_picked.Length > 0) Pick([]);
        var (tree, sort, down, text) = (_tree!, _sort, _down, SearchBox.Text.Trim());
        var (nodes, bytes) = await Task.Run(() =>
        {
            var under = tree.Under(scope);
            var q = Query.Parse(text);
            var hits = Enumerable.Range(0, tree.Count).AsParallel().AsOrdered().Where(i => under[i] && !tree.IsFolder(i) && q.Matches(tree, i)).ToArray();
            if (sort is SortBy.Disk or SortBy.Modified)
            {
                var from = sort == SortBy.Disk ? tree.Disk : tree.Modified;
                Array.Sort(Array.ConvertAll(hits, i => down ? -from[i] : from[i]), hits);
            }
            else Array.Sort(hits, tree.Comparer(sort, down));
            return (hits, hits.Sum(i => tree.Is(i, NodeFlags.HardLink) ? 0 : tree.Disk[i]));
        });
        if (version != _filesVersion || tree != _tree) return;
        Swap(() =>
        {
            FileList.ItemsSource = new FileRows(tree, nodes);
        });
        if (Current == FileList) InfoText.Text = nodes.Length == 0 ? $"Nothing in {tree.Name(scope)} matches" : $"{Format.Count(nodes.Length, "file", "files")} in {tree.Name(scope)}, {Format.Bytes(bytes)}";
    }

    void FillTypes()
    {
        var t = _tree!;
        var under = t.Under(_scope);
        var disk = new long[t.Extensions.Count];
        var files = new int[t.Extensions.Count];
        for (int i = _scope; i < t.Count; i++)
            if (under[i] && !t.IsFolder(i)) { files[t.Ext[i]]++; if (!t.Is(i, NodeFlags.HardLink)) disk[t.Ext[i]] += t.Disk[i]; }
        TypeList.ItemsSource = Enumerable.Range(0, disk.Length).Where(e => files[e] > 0).OrderByDescending(e => disk[e])
            .Select(e => new TypeRow(t.Extensions[e], t.ExtCategory[e], disk[e], files[e], t.Disk[_scope])).ToList();
        InfoText.Text = "Pick a type to light it up on the map. Double-click to list its files.";
    }

    // ---- duplicates ----

    void FillCopies()
    {
        var t = _tree!;
        var rows = new List<object>();
        long extra = 0;
        foreach (var g in _copies)
        {
            var live = g.Files.Where(f => !t.Is(f, NodeFlags.Deleted) && Alive(f)).ToArray();
            if (live.Length < 2) continue;
            extra += g.Size * (live.Length - 1);
            rows.Add(new GroupRow(g, live.Length));
            rows.AddRange(live.Select(f => new Row(t, f)));
        }
        Swap(() => CopyList.ItemsSource = rows);
        if (_copies.Count > 0 && rows.Count == 0) { _copies = []; BuildHeads(); InfoText.Text = "No extra copies left"; return; }
        InfoText.Text = _copies.Count == 0 ? $"Compares file contents in {t.Name(_scope)}" : $"{Format.Bytes(extra)} in extra copies";
    }

    bool Alive(int n) { for (; n > 0; n = _tree!.Parent[n]) if (_tree!.Is(n, NodeFlags.Deleted)) return false; return true; }

    async void FindCopies(object s, RoutedEventArgs e)
    {
        if (_work != null || _tree is not { } t) return;
        var work = _work = new CancellationTokenSource();
        long min = long.Parse((string)((ComboBoxItem)CopiesMin.SelectedItem).Tag);
        ShowBusy("Looking for duplicates", "Comparing sizes");
        try
        {
            long shown = 0;
            _copies = await Task.Run(() => Duplicates.Find(t, _scope, min, (done, all) =>
            {
                long now = Environment.TickCount64;
                if (now - Interlocked.Read(ref shown) < 80) return;
                Interlocked.Exchange(ref shown, now);
                Dispatcher.BeginInvoke(() => ShowProgress(all == 0 ? 1 : (double)done / all, $"Compared {Format.Bytes(done)} of {Format.Bytes(all)}"));
            }, work.Token));
            RefreshList();
            if (_copies.Count == 0) InfoText.Text = "No identical files found";
        }
        catch (OperationCanceledException) { }
        catch (AggregateException a) { Say("The search stopped: " + a.InnerException?.Message); }
        finally { _work = null; Busy.Visibility = Visibility.Collapsed; }
    }

    // ---- map colours ----

    void BuildLegend()
    {
        Legend.Children.Clear();
        for (int i = 0; i < Categories.Names.Length; i++)
        {
            var text = new StackPanel { Orientation = Orientation.Horizontal, Children = { new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(2.5), Background = Theme.Of((Category)i), Margin = new Thickness(0, 0, 7, 0) }, new TextBlock { Text = Categories.Names[i] } } };
            var b = new ToggleButton { Style = (Style)FindResource("Chip"), Content = text, Tag = (Category)i };
            AutomationProperties.SetName(b, "Highlight " + Categories.Names[i]);
            b.Click += (_, _) => { foreach (ToggleButton o in Legend.Children) if (o != b) o.IsChecked = false; ApplyHighlight(); };
            Legend.Children.Add(b);
        }
    }

    void HighlightTypes()
    {
        if (TypeList.SelectedItem != null) foreach (ToggleButton o in Legend.Children) o.IsChecked = false;
        ApplyHighlight();
    }

    void ApplyHighlight()
    {
        if (_tree is not { } t) return;
        if (TypeList.SelectedItem is TypeRow r) { int id = t.Extensions.IndexOf(r.Ext); Map.Highlight = n => t.Ext[n] == id; }
        else if (Legend.Children.OfType<ToggleButton>().FirstOrDefault(b => b.IsChecked == true)?.Tag is Category c) Map.Highlight = n => t.CategoryOf(n) == c;
        else Map.Highlight = null;
    }

    // ---- selection and actions ----

    void Reveal(int n)
    {
        if (_tree == null) return;
        if (Current == FolderList && _tree.IsWithin(n, _scope))
        {
            for (int p = n; p != _scope;) _open.Add(p = _tree.Parent[p]);
            _picked = [n];
            FillFolders();
            if (FolderList.SelectedItem != null) FolderList.ScrollIntoView(FolderList.SelectedItem);
        }
        Pick([n]);
    }

    void Pick(int[] nodes)
    {
        _picked = nodes;
        var t = _tree!;
        bool one = nodes.Length == 1;
        Map.Selected = one ? nodes[0] : -1;
        Actions.Visibility = nodes.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        EnterButton.Visibility = one && t.IsFolder(nodes[0]) && nodes[0] != _scope ? Visibility.Visible : Visibility.Collapsed;
        RevealButton.Visibility = one ? Visibility.Visible : Visibility.Collapsed;
        RecycleButton.IsEnabled = nodes.All(n => n != 0 && !t.Is(n, NodeFlags.System));
        bool drive = t.RootPath.Length == 3;
        AdminButton.Visibility = nodes.Length == 0 && !t.UsedFastScan && t.UnreadableFolders > 0 && drive ? Visibility.Visible : Visibility.Collapsed;
        ShowGauge(nodes.Length == 0);
        if (one)
        {
            int n = nodes[0];
            PickName.Text = t.PathOf(n);
            PickInfo.Text = $"{Format.Bytes(t.Disk[n])} on disk, {Format.Bytes(t.Size[n])} actual size" + (t.IsFolder(n) ? ", " + Format.Count(t.FileCount[n], "file", "files") : "") + (t.Modified[n] > 0 ? $", modified {Format.Date(t.Modified[n])}" : "");
        }
        else if (nodes.Length > 1)
        {
            PickName.Text = $"{nodes.Length:N0} items selected";
            PickInfo.Text = $"{Format.Bytes(Outermost().Where(n => !t.Is(n, NodeFlags.HardLink)).Sum(n => t.Disk[n]))} on disk";
        }
        else
        {
            PickName.Text = $"{Format.Count(t.FileCount[0], "file", "files")}, {Format.Bytes(t.Disk[0])} on disk";
            string hidden = "";
            if (t.UnreadableFolders > 0)
            {
                long missing = 0;
                if (drive) try { var i = new DriveInfo(t.RootPath); missing = i.TotalSize - i.TotalFreeSpace - t.Disk[0]; } catch (IOException) { }
                hidden = missing > 100 << 20 ? $". About {Format.Bytes(missing)} more is in protected folders and system files." : $". {Format.Count(t.UnreadableFolders, "folder", "folders")} couldn't be read.";
            }
            PickInfo.Text = $"Scanned in {t.Elapsed.TotalSeconds:0.0} seconds{hidden}";
        }
    }

    /// <summary>Shows how full the scanned drive is. A selection needs the room for its path, and network folders have no drive to show.</summary>
    void ShowGauge(bool wanted)
    {
        string root = Path.GetPathRoot(_tree!.RootPath) ?? "";
        long total = 0, free = 0;
        if (wanted && root.Length == 3)
            try { var d = new DriveInfo(root); (total, free) = (d.TotalSize, d.AvailableFreeSpace); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { total = 0; }
        bool show = total > 0;
        Gauge.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        GaugeColumn.Width = new GridLength(show ? 53 : 0, GridUnitType.Star);
        // Sharing the strip leaves less width, so let the words run onto another line instead of being cut off.
        PickName.TextWrapping = PickInfo.TextWrapping = show ? TextWrapping.Wrap : TextWrapping.NoWrap;
        if (!show) return;
        // Rounded down, so it only says 100% when nothing is left.
        GaugeFull.Text = $"{root[..2]} is {(int)(100.0 * (total - free) / total)}% full";
        GaugeFree.Text = $"{Format.Bytes(free)} free of {Format.Bytes(total)}";
        GaugeBar.Child = UsageBar(total, free);
    }

    /// <summary>The selection without anything already inside another selected folder.</summary>
    int[] Outermost()
    {
        var set = _picked.ToHashSet();
        return _picked.Where(n => { for (int p = n; p != 0;) if (set.Contains(p = _tree!.Parent[p])) return false; return true; }).ToArray();
    }

    void ShowMenu()
    {
        if (_picked.Length == 0) return;
        var t = _tree!;
        var m = new ContextMenu();
        void Item(string text, Action act, bool enabled = true) { var i = new MenuItem { Header = text, IsEnabled = enabled }; i.Click += (_, _) => act(); m.Items.Add(i); }
        if (_picked.Length == 1)
        {
            int n = _picked[0];
            string path = t.PathOf(n);
            if (t.IsFolder(n)) Item("Look inside", () => Enter(n));
            Item("Open", () => Try(() => Shell.Open(path)));
            Item("Show in Explorer", () => Shell.Reveal(path));
        }
        Item(_picked.Length == 1 ? "Copy path" : "Copy paths", () => Try(() => Clipboard.SetText(string.Join(Environment.NewLine, _picked.Select(t.PathOf)))));
        m.Items.Add(new Separator());
        Item("Move to Recycle Bin", () => RecycleSelected(this, new()), RecycleButton.IsEnabled);
        m.PlacementTarget = this;
        m.Placement = PlacementMode.MousePoint;
        m.IsOpen = true;
    }

    // ---- Windows' own cleanup tools ----

    void ShowCleanup(object sender, RoutedEventArgs e)
    {
        bool scanned = Results.Visibility == Visibility.Visible && _tree != null;
        string root = scanned ? Path.GetPathRoot(_tree!.RootPath)! : "";
        string drive = root.Length == 3 ? root[..2] : Path.GetPathRoot(Environment.SystemDirectory)![..2];
        var m = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        void Item(string name, string what, Action act)
        {
            var about = new TextBlock { Text = what, FontSize = 12, Margin = new Thickness(0, 1, 0, 0) };
            about.SetResourceReference(TextBlock.ForegroundProperty, "Soft");
            var i = new MenuItem { Header = new StackPanel { Margin = new Thickness(0, 3, 0, 3), Children = { new TextBlock { Text = name }, about } } };
            AutomationProperties.SetName(i, name);
            i.Click += (_, _) => OpenTool(act, scanned);
            m.Items.Add(i);
        }
        Item("Temporary files", "Opens Storage settings. Choose Temporary files there.", () => Shell.Open("ms-settings:storagesense"));
        Item("Cleanup recommendations", "Large, unused and temporary files Windows suggests", () => Shell.Open("ms-settings:storagerecommendations"));
        Item($"Disk Cleanup for {drive}", "The classic tool, including old Windows Update files", () => Shell.DiskCleanup(drive));
        m.Items.Add(new Separator());
        Item("Uninstall apps", "Opens the list of installed apps", () => Shell.Open("ms-settings:appsfeatures"));
        Item("Automatic cleanup", "Opens Storage Sense, which can tidy up on a schedule", () => Shell.Open("ms-settings:storagepolicies"));
        Item("Recycle Bin", "Look through it, then empty it to get the space back", () => Shell.Open("shell:RecycleBinFolder"));
        m.IsOpen = true;
    }

    void OpenTool(Action open, bool scanned)
    {
        try
        {
            open();
            if (scanned) { Pick([]); (PickName.Text, PickInfo.Text) = ("Opened in Windows", "When you've finished cleaning up, choose Rescan to see the difference."); }
        }
        catch (Exception e) when (e is Win32Exception or IOException)
        {
            if (scanned) (PickName.Text, PickInfo.Text) = ("Windows couldn't open that tool", e.Message);
            else HomeError.Text = "Windows couldn't open that tool: " + e.Message;
        }
    }

    void Try(Action a)
    {
        try { a(); }
        catch (Exception e) when (e is Win32Exception or IOException or System.Runtime.InteropServices.ExternalException) { PickInfo.Text = e.Message; }
    }

    void RevealSelected(object s, RoutedEventArgs e) { if (_picked.Length == 1) Shell.Reveal(_tree!.PathOf(_picked[0])); }

    void RecycleSelected(object s, RoutedEventArgs e)
    {
        var t = _tree!;
        var items = Outermost();
        if (items.Length == 0 || items.Any(n => n == 0 || t.Is(n, NodeFlags.System))) return;
        var paths = items.Select(t.PathOf).ToArray();
        long bytes = items.Where(n => !t.Is(n, NodeFlags.HardLink)).Sum(n => t.Disk[n]);
        AskTitle.Text = items.Length == 1 ? $"Move “{t.Name(items[0])}” to the Recycle Bin?" : $"Move {items.Length:N0} items to the Recycle Bin?";
        AskText.Text = $"{Format.Bytes(bytes)}{(items.Any(t.IsFolder) ? $" in {Format.Count(items.Sum(n => (long)t.FileCount[n]), "file", "files")}" : "")}. You can restore it from the Recycle Bin. The space comes back once the bin is emptied.";

        var warn = new List<string>();
        var guarded = new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData }
            .Select(Environment.GetFolderPath).Append(Path.GetPathRoot(Environment.SystemDirectory) + "Users").ToArray();
        static bool Inside(string p, string dir) => p.Equals(dir, StringComparison.OrdinalIgnoreCase) || p.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase);
        if (paths.Any(p => guarded[..4].Any(g => Inside(p, g)) || guarded.Any(g => Inside(g, p)))) warn.Add("Windows or installed apps may depend on this. To remove an app, uninstall it in Settings instead.");
        if (paths.Any(Shell.IsTemporary)) warn.Add("These are temporary files, and some may be in use. Clean up > Temporary files lets Windows choose what to clear.");
        if (_copies.Any(g => g.Files.Count(f => Alive(f)) is > 0 and var live && g.Files.Count(f => Alive(f) && items.Any(i => t.IsWithin(f, i))) == live)) warn.Add("This includes every copy of at least one duplicated file.");
        AskWarning.Text = string.Join("\n", warn);
        AskWarning.Visibility = warn.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        (AskYes.Content, AskNo.Content) = ("Move to Recycle Bin", "Keep");
        _onConfirm = () => Recycle(items, paths);
        Ask.Visibility = Visibility.Visible;
        AskNo.Focus();
    }

    void AskCancel(object s, RoutedEventArgs e) { Ask.Visibility = Visibility.Collapsed; _onConfirm = null; Current.Focus(); }
    void AskConfirm(object s, RoutedEventArgs e) { var go = _onConfirm; AskCancel(s, e); go?.Invoke(); }

    void Recycle(int[] items, string[] paths)
    {
        var t = _tree!;
        long before = t.Disk[0];
        Cursor = Cursors.Wait;
        string? problem = Shell.Recycle(new WindowInteropHelper(this).Handle, paths);
        Cursor = null;
        // Trust the disk, not the return value: only drop what is really gone.
        for (int i = 0; i < items.Length; i++) if (!Shell.Exists(paths[i])) t.Remove(items[i]);
        if (!Alive(_scope)) { int n = _scope; while (!Alive(n)) n = t.Parent[n]; var keep = _copies; SetScope(n); _copies = keep; }
        else { Map.Refresh(); RefreshList(); }
        Pick([]);
        PickName.Text = before == t.Disk[0] && problem != null ? "Nothing was moved" : $"Moved {Format.Bytes(before - t.Disk[0])} to the Recycle Bin";
        PickInfo.Text = problem ?? "Empty the Recycle Bin to get the space back.";
        AdminButton.Visibility = Visibility.Collapsed;
    }

    // ---- search and export ----

    void SearchChanged(object s, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        _typing.Stop();
        if (_tree != null) _typing.Start();
    }

    async void ExportCsv(object s, RoutedEventArgs e)
    {
        if (_tree is not { } t) return;
        var d = new SaveFileDialog { Filter = "CSV spreadsheet|*.csv", FileName = "Files.csv" };
        if (d.ShowDialog(this) != true) return;
        var nodes = Current == FileList && FileList.ItemsSource is FileRows f ? f.Nodes : null;
        int scope = _scope;
        try
        {
            await Task.Run(() =>
            {
                if (nodes == null)
                {
                    var under = t.Under(scope);
                    nodes = Enumerable.Range(0, t.Count).Where(i => under[i] && !t.IsFolder(i)).OrderByDescending(i => t.Disk[i]).ToArray();
                }
                using var w = new StreamWriter(d.FileName, false, new UTF8Encoding(true));
                w.WriteLine("Path,Size on disk (bytes),Size (bytes),Modified,Kind");
                foreach (int n in nodes)
                    w.WriteLine($"\"{t.PathOf(n)}\",{t.Disk[n]},{t.Size[n]},{(t.Modified[n] > 0 ? DateTime.FromFileTimeUtc(t.Modified[n]).ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "")},{Categories.Names[(int)t.CategoryOf(n)]}");
            });
            PickName.Text = $"Saved {Format.Count(nodes!.Length, "file", "files")} to {d.FileName}";
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { PickName.Text = "The list wasn't saved"; PickInfo.Text = x.Message; }
    }
}
