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

        public Picture Paint(int root)
        {
            Fill(0, 0, w, h, panel, 0);
            Folder(root, 0, 0, w, h, 0);
            return new(w, h, _px, _tiles);
        }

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
            bool header = depth > 0 && fw >= 56 * dpi && fh >= 44 * dpi;
            uint bg = Theme.Mix(panel, ink, 0.04 + 0.024 * Math.Min(depth, 5));
            if (depth > 0)
            {
                Fill(x, y, fw, fh, bg, 0);
                _tiles.Add(new(x, y, fw, fh, n, true, header, bg));
            }
            int pad = depth == 0 ? 0 : fw > 16 && fh > 16 ? _pad : 1;
            double ix = x + pad, iy = y + (header ? _header : pad), iw = fw - 2 * pad, ih = fh - pad - (header ? _header : pad);
            if (iw < 2 || ih < 2) return;

            var kids = t.Children(n);
            double left = 0;
            foreach (int k in kids) if (Counts(k)) left += t.Disk[k];
            if (left <= 0) return;
            double scale = iw * ih / left;

            // Squarified layout: fill the short side with rows, stopping each row when tiles would get thinner.
            for (int i = 0; i < kids.Length && iw >= 1 && ih >= 1;)
            {
                double side = Math.Min(iw, ih), sum = 0, best = double.MaxValue, biggest = 0;
                int end = i;
                for (; end < kids.Length; end++)
                {
                    if (!Counts(kids[end])) continue;
                    double a = t.Disk[kids[end]] * scale;
                    if (biggest == 0) biggest = a;
                    double s = sum + a, worst = Math.Max(side * side * biggest / (s * s), s * s / (side * side * a));
                    if (worst > best) break;
                    (best, sum) = (worst, s);
                }
                if (sum <= 0) break;
                if (biggest < 1.5) { Fill((int)ix, (int)iy, (int)iw, (int)ih, Theme.Mix(bg, ink, 0.12), 0); break; } // too small to draw apart
                double thick = sum / side, along = 0;
                for (int k = i; k < end; k++)
                {
                    if (!Counts(kids[k])) continue;
                    double len = t.Disk[kids[k]] * scale / thick;
                    if (iw >= ih) Place(kids[k], ix, iy + along, thick, len, depth); else Place(kids[k], ix + along, iy, len, thick, depth);
                    along += len;
                }
                if (iw >= ih) { ix += thick; iw -= thick; } else { iy += thick; ih -= thick; }
                i = end;
            }
        }

        bool Counts(int k) => t.Disk[k] > 0 && (t.Flags[k] & (NodeFlags.HardLink | NodeFlags.Deleted)) == 0;

        void Place(int n, double x, double y, double tw, double th, int depth)
        {
            int l = (int)Math.Round(x), top = (int)Math.Round(y), r = Math.Min(w, (int)Math.Round(x + tw)), b = Math.Min(h, (int)Math.Round(y + th));
            int gap = tw > 4 && th > 4 ? 1 : 0;
            r -= gap; b -= gap;
            if (r <= l || b <= top) return;
            if (t.IsFolder(n) && r - l >= 6 && b - top >= 6) { Folder(n, l, top, r - l, b - top, depth + 1); return; }
            int file = n;
            while (t.IsFolder(file)) { var kids = t.Children(file); if (kids.Length == 0 || t.Disk[kids[0]] == 0) break; file = kids[0]; }
            uint c = fill[(int)t.CategoryOf(file)];
            if (highlight != null && !highlight(file)) c = Theme.Mix(c, panel, 0.86);
            Fill(l, top, r - l, b - top, c, 0.16);
            _tiles.Add(new(l, top, r - l, b - top, n, t.IsFolder(n), false, c));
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
