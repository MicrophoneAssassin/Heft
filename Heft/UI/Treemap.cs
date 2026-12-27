using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Heft.Core;

namespace Heft.UI;

/// <summary>Every file as a rectangle sized by the space it takes, nested inside its folders.</summary>
public sealed class Treemap : FrameworkElement
{
    record struct Tile(int X, int Y, int W, int H, int Node, bool Folder, bool Header, uint Color);
    sealed record Picture(int W, int H, int[] Pixels, List<Tile> Tiles);

    readonly DrawingVisual _overlay = new();
    FileTree? _tree;
    int _root, _hover = -1, _selected = -1, _version;
    Picture? _picture;
    WriteableBitmap? _bitmap;
    Point _mouse;
    Func<int, bool>? _highlight;

    public event Action<int>? Picked, Entered, MenuWanted;

    public Treemap()
    {
        AddVisualChild(_overlay);
        Focusable = false;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        Theme.Changed += Refresh;
        SizeChanged += (_, _) => Refresh();
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _overlay;
    double Dpi => VisualTreeHelper.GetDpi(this).DpiScaleX;

    public void Show(FileTree? tree, int root)
    {
        if (!ReferenceEquals(tree, _tree)) _selected = -1;
        (_tree, _root, _hover) = (tree, root, -1);
        Refresh();
    }

    public int Selected { get => _selected; set { _selected = value; DrawOverlay(); } }

    /// <summary>Dims every file the test rejects. Null shows all of them at full strength.</summary>
    public Func<int, bool>? Highlight { set { if (_highlight == null && value == null) return; _highlight = value; Refresh(); } }

    public async void Refresh()
    {
        int version = ++_version;
        double dpi = Dpi;
        int w = (int)(ActualWidth * dpi), h = (int)(ActualHeight * dpi);
        if (_tree is not { } tree || w < 8 || h < 8) { _picture = null; _bitmap = null; InvalidateVisual(); DrawOverlay(); return; }
        var painter = new Painter(tree, w, h, dpi, _highlight, Theme.Fill, Theme.Value("Panel"), Theme.Value("Ink"), Theme.Fleece);
        int root = _root;
        var picture = await Task.Run(() => painter.Paint(root));
        if (version != _version) return;
        _picture = picture;
        _bitmap = new WriteableBitmap(w, h, 96 * dpi, 96 * dpi, PixelFormats.Bgr32, null);
        _bitmap.WritePixels(new Int32Rect(0, 0, w, h), picture.Pixels, w * 4, 0);
        InvalidateVisual();
        DrawOverlay();
    }

    sealed class Painter(FileTree t, int w, int h, double dpi, Func<int, bool>? highlight, uint[] fill, uint panel, uint ink, bool fleece)
    {
        readonly int[] _px = new int[w * h];
        readonly List<Tile> _tiles = new(8192);
        readonly int _header = (int)(20 * dpi), _pad = Math.Max(1, (int)(2 * dpi));
        readonly double _smallest = 90 * dpi * dpi; // files that would be smaller than this are drawn together
        readonly int _kinds = fill.Length;
        long[] _held = [];
        int[] _row = []; // where each folder's figures start in _held

        public Picture Paint(int root)
        {
            Tally(root);
            Fill(0, 0, w, h, panel, 0);
            Folder(root, 0, 0, w, h, 0);
            return new(w, h, _px, _tiles);
        }

        /// <summary>Adds up how much of each kind every folder holds: first what the highlight dims, then what it leaves lit.</summary>
        void Tally(int root)
        {
            int slots = _kinds * 2;
            var row = new int[t.Count];
            int folders = 0;
            for (int i = root; i < t.Count; i++) row[i] = t.IsFolder(i) && (i == root || row[t.Parent[i]] >= 0) ? folders++ : -1;
            _row = row;
            _held = new long[(long)folders * slots];
            for (int i = t.Count - 1; i > root; i--)
            {
                int up = row[t.Parent[i]];
                if (t.Parent[i] < root || up < 0 || !Counts(i)) continue;
                if (row[i] >= 0) for (int k = 0; k < slots; k++) _held[(long)up * slots + k] += _held[(long)row[i] * slots + k];
                else if (!t.IsFolder(i)) _held[(long)up * slots + Slot(i)] += t.Disk[i];
            }
        }

        int Slot(int file) => (int)t.CategoryOf(file) + (highlight == null || highlight(file) ? _kinds : 0);

        uint Shade(int slot) => slot >= _kinds ? fill[slot - _kinds] : Theme.Mix(fill[slot], panel, 0.86);

        void Fill(int x, int y, int fw, int fh, uint color, double shade)
        {
            for (int j = 0; j < fh; j++)
            {
                // A gentle top-to-bottom falloff keeps neighbours of one colour apart.
                uint c = shade == 0 ? color : Theme.Mix(color, 0, shade * j / Math.Max(1, fh));
                var row = _px.AsSpan((y + j) * w + x, fw);
                if (fleece && shade > 0) for (int i = 0; i < fw; i++) row[i] = (int)Pile.At(c, x + i, y + j);
                else row.Fill((int)c);
            }
        }

        void Folder(int n, int x, int y, int fw, int fh, int depth)
        {
            // A name and a frame take room from the files, so deeper folders need more of it to get them.
            bool header = depth > 0 && fw >= (depth <= 2 ? 52 : 64) * dpi && fh >= (depth <= 2 ? 44 : 64) * dpi;
            if (depth > 0)
            {
                uint bg = Theme.Mix(panel, ink, 0.04 + 0.024 * Math.Min(depth, 5));
                if (header) Fill(x, y, fw, fh, bg, 0);
                _tiles.Add(new(x, y, fw, fh, n, true, header, bg));
            }
            int pad = header ? _pad : 0;
            double ix = x + pad, iy = y + (header ? _header : 0), iw = fw - 2 * pad, ih = fh - pad - (header ? _header : 0);
            if (iw < 1 || ih < 1) return;

            var kids = new List<int>();
            double left = 0;
            foreach (int k in t.Children(n)) if (Counts(k)) { kids.Add(k); left += t.Disk[k]; }
            if (left <= 0) return;
            double scale = iw * ih / left;
            int shown = 0;
            while (shown < kids.Count && t.Disk[kids[shown]] * scale >= _smallest) shown++;
            // One leftover may as well be itself.
            if (shown == kids.Count - 1) shown++;

            var sizes = new List<double>(shown);
            for (int i = 0; i < shown; i++) sizes.Add(t.Disk[kids[i]] * scale);
            var rest = Squarify(sizes, ix, iy, iw, ih, (i, l, top, tw, th) =>
            {
                int k = kids[i];
                if (!t.IsFolder(k)) Block(k, Slot(k), l, top, tw, th);
                else if (tw * (double)th >= 6 * _smallest && Math.Min(tw, th) >= 12 * dpi) Folder(k, l, top, tw, th, depth + 1);
                else
                {
                    _tiles.Add(new(l, top, tw, th, k, true, false, 0));
                    Together([k], l, top, tw, th);
                }
            });
            if (shown < kids.Count) Together(kids[shown..], rest.X, rest.Y, rest.W, rest.H);
        }

        /// <summary>Draws things too small to tell apart as one block for each kind of file in them. The folder around them answers for the pointer.</summary>
        void Together(List<int> nodes, double x, double y, double tw, double th)
        {
            int slots = _kinds * 2;
            var held = new long[slots];
            foreach (int n in nodes)
                if (t.IsFolder(n)) for (int k = 0; k < slots; k++) held[k] += _held[(long)_row[n] * slots + k];
                else held[Slot(n)] += t.Disk[n];
            var order = Enumerable.Range(0, slots).Where(k => held[k] > 0).OrderByDescending(k => held[k]).ToList();
            // Kinds with too little to see give their room to the rest.
            double area = tw * th, all = order.Sum(k => (double)held[k]);
            while (order.Count > 1 && held[order[^1]] / all * area < _smallest / 2) { all -= held[order[^1]]; order.RemoveAt(order.Count - 1); }
            if (order.Count == 0) return;
            Squarify(order.ConvertAll(k => held[k] / all * area), x, y, tw, th, (i, l, top, bw, bh) => Block(-1, order[i], l, top, bw, bh));
        }

        /// <summary>Fills the short side with rows, stopping each row when tiles would get thinner. Areas run from large to small. Returns the space left over.</summary>
        (double X, double Y, double W, double H) Squarify(List<double> areas, double x, double y, double rw, double rh, Action<int, int, int, int, int> place)
        {
            for (int i = 0; i < areas.Count && rw > 0 && rh > 0;)
            {
                double side = Math.Min(rw, rh), sum = 0, best = double.MaxValue;
                int end = i;
                for (; end < areas.Count; end++)
                {
                    double s = sum + areas[end], worst = Math.Max(side * side * areas[i] / (s * s), s * s / (side * side * areas[end]));
                    if (worst > best) break;
                    (best, sum) = (worst, s);
                }
                double thick = sum / side, along = 0;
                for (int k = i; k < end; k++)
                {
                    double len = areas[k] / thick;
                    if (rw >= rh) Snap(k, x, y + along, thick, len); else Snap(k, x + along, y, len, thick);
                    along += len;
                }
                if (rw >= rh) { x += thick; rw -= thick; } else { y += thick; rh -= thick; }
                i = end;
            }
            return (x, y, Math.Max(0, rw), Math.Max(0, rh));

            void Snap(int i, double left, double top, double tw, double th)
            {
                int l = (int)Math.Round(left), u = (int)Math.Round(top), r = Math.Min(w, (int)Math.Round(left + tw)), b = Math.Min(h, (int)Math.Round(top + th));
                if (r - l > 4) r--;
                if (b - u > 4) b--;
                if (r > l && b > u) place(i, l, u, r - l, b - u);
            }
        }

        bool Counts(int k) => t.Disk[k] > 0 && (t.Flags[k] & (NodeFlags.HardLink | NodeFlags.Deleted)) == 0;

        void Block(int file, int slot, int x, int y, int bw, int bh)
        {
            uint c = Shade(slot);
            Fill(x, y, bw, bh, c, 0.16);
            if (file >= 0) _tiles.Add(new(x, y, bw, bh, file, false, false, c));
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (_bitmap == null || _picture == null || _tree == null) return;
        double dpi = Dpi;
        dc.DrawImage(_bitmap, new Rect(0, 0, _picture.W / dpi, _picture.H / dpi));
        int budget = 900;
        foreach (var t in _picture.Tiles)
        {
            double w = t.W / dpi, h = t.H / dpi;
            if (t.Folder ? !t.Header : w < 52 || h < 20) continue;
            if (budget-- == 0) break;
            var ink = t.Folder ? (Brush)FindResource("Ink") : Theme.Luminance(t.Color) > 0.36 ? Brushes.Black : Brushes.White;
            double x = t.X / dpi + 6, y = t.Y / dpi + (t.Folder ? 2 : 4), room = w - 12;
            if (Theme.Fleece && !t.Folder && h > 34) // sewn on like a patch
            {
                var thread = new Pen(ink, 1) { DashStyle = new DashStyle([4, 3], 0) };
                dc.PushOpacity(0.55);
                dc.DrawRoundedRectangle(null, thread, new Rect(t.X / dpi + 3.5, t.Y / dpi + 3.5, w - 7, h - 7), 2, 2);
                dc.Pop();
                (x, y, room) = (x + 3, y + 3, room - 6);
            }
            if (t.Folder && w > 150)
            {
                var size = Text(Format.Bytes(_tree.Disk[t.Node]), 11.5, (Brush)FindResource("Soft"), 90);
                dc.DrawText(size, new Point(x + room - size.Width, y + 0.5));
                room -= size.Width + 8;
            }
            dc.DrawText(Text(_tree.Name(t.Node), t.Folder ? 12 : 12, ink, room, t.Folder), new Point(x, y));
            if (!t.Folder && h > 42) dc.DrawText(Text(Format.Bytes(_tree.Disk[t.Node]), 11.5, ink, room), new Point(x, y + 16));
        }
    }

    static readonly Typeface Plain = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    static readonly Typeface Strong = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    FormattedText Text(string s, double size, Brush ink, double room, bool strong = false) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, strong ? Strong : Plain, size, ink, Dpi) { MaxTextWidth = Math.Max(1, room), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };

    // ---- pointer ----

    int At(Point p)
    {
        if (_picture == null) return -1;
        double dpi = Dpi;
        int x = (int)(p.X * dpi), y = (int)(p.Y * dpi);
        for (int i = _picture.Tiles.Count - 1; i >= 0; i--) // children come after their folder
        {
            var t = _picture.Tiles[i];
            if (x >= t.X && x < t.X + t.W && y >= t.Y && y < t.Y + t.H) return t.Node;
        }
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e) { _mouse = e.GetPosition(this); _hover = At(_mouse); DrawOverlay(); }
    protected override void OnMouseLeave(MouseEventArgs e) { _hover = -1; DrawOverlay(); }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        int n = At(e.GetPosition(this));
        if (n < 0 || _tree == null) return;
        if (e.ClickCount == 2)
        {
            // Step one level toward whatever was clicked.
            while (_tree.Parent[n] != _root && n > _root) n = _tree.Parent[n];
            if (_tree.IsFolder(n)) Entered?.Invoke(n);
        }
        else Picked?.Invoke(n);
        e.Handled = true;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        int n = At(e.GetPosition(this));
        if (n < 0) return;
        Picked?.Invoke(n);
        MenuWanted?.Invoke(n);
        e.Handled = true;
    }

    void DrawOverlay()
    {
        using var dc = _overlay.RenderOpen();
        if (_picture == null || _tree == null) return;
        double dpi = Dpi;
        var ink = (Brush)FindResource("Ink");
        void Outline(int node, double thick)
        {
            int shown = node;
            Tile? found = null;
            while (found == null && shown > _root) // too small to be drawn: outline the folder that holds it
            {
                foreach (var t in _picture.Tiles) if (t.Node == shown) { found = t; break; }
                shown = _tree.Parent[shown];
            }
            if (found is not { } f) return;
            var r = new Rect(f.X / dpi, f.Y / dpi, f.W / dpi, f.H / dpi);
            r.Inflate(-thick / 2, -thick / 2);
            if (r.IsEmpty) return;
            dc.DrawRectangle(null, new Pen((Brush)FindResource("Panel"), thick + 2), r);
            dc.DrawRectangle(null, new Pen(ink, thick), r);
        }
        if (_selected > _root) Outline(_selected, 2.5);
        if (_hover <= _root) return;
        Outline(_hover, 1.5);

        var name = Text(_tree.Name(_hover), 13, ink, 340, true);
        string kind = _tree.IsFolder(_hover) ? Format.Count(_tree.FileCount[_hover], "file", "files") : Categories.Names[(int)_tree.CategoryOf(_hover)];
        var info = Text($"{Format.Bytes(_tree.Disk[_hover])}  ·  {kind}", 12, (Brush)FindResource("Soft"), 340);
        double w = Math.Max(name.Width, info.Width) + 24, h = 50;
        double x = Math.Clamp(_mouse.X + 14, 0, Math.Max(0, ActualWidth - w)), y = _mouse.Y + 18 + h > ActualHeight ? _mouse.Y - h - 8 : _mouse.Y + 18;
        dc.DrawRoundedRectangle((Brush)FindResource("Panel"), new Pen((Brush)FindResource("Line"), 1), new Rect(x, y, w, h), 6, 6);
        dc.DrawText(name, new Point(x + 12, y + 7));
        dc.DrawText(info, new Point(x + 12, y + 26));
    }
}
