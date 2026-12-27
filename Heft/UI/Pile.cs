using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Heft.UI;

/// <summary>Brushed fleece: a small repeating field of tufts, lit from the top left.</summary>
public static class Pile
{
    const int Size = 256;
    static readonly Lazy<short[]> Light = new(Knit);

    static short[] Knit()
    {
        var random = new Random(4);
        var height = new double[Size * Size];
        // Two layers of smooth noise. Both cell sizes divide Size, so the tile repeats without a seam.
        foreach (var (cell, tall) in new[] { (8, 1.0), (4, 0.45) })
        {
            int n = Size / cell;
            var knots = new double[n * n];
            for (int i = 0; i < knots.Length; i++) knots[i] = random.NextDouble() * tall;
            static double Ease(double t) => t * t * (3 - 2 * t);
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    int l = x / cell, t = y / cell, r = (l + 1) % n, b = (t + 1) % n;
                    double u = Ease((double)(x % cell) / cell), v = Ease((double)(y % cell) / cell);
                    height[y * Size + x] += (knots[t * n + l] * (1 - u) + knots[t * n + r] * u) * (1 - v) + (knots[b * n + l] * (1 - u) + knots[b * n + r] * u) * v;
                }
        }
        var light = new short[Size * Size];
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                double slope = height[(y + 1) % Size * Size + (x + 1) % Size] - height[(y + Size - 1) % Size * Size + (x + Size - 1) % Size];
                light[y * Size + x] = (short)(256 + Math.Clamp(slope * 70, -34, 24));
            }
        return light;
    }

    /// <summary>The colour as it looks at one pixel of the fabric.</summary>
    public static uint At(uint color, int x, int y)
    {
        int k = Light.Value[(y & Size - 1) * Size + (x & Size - 1)];
        static uint Part(uint v, int k) => (uint)Math.Min(255, (int)v * k >> 8);
        return Part(color >> 16 & 255, k) << 16 | Part(color >> 8 & 255, k) << 8 | Part(color & 255, k);
    }

    public static Brush Brush(uint color)
    {
        var pixels = new uint[Size * Size];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = At(color, i % Size, i / Size);
        var picture = BitmapSource.Create(Size, Size, 96, 96, PixelFormats.Bgr32, null, pixels, Size * 4);
        var brush = new ImageBrush(picture) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, Size, Size), Stretch = Stretch.Fill };
        brush.Freeze();
        return brush;
    }
}

/// <summary>The zip between the list and the map. Only the fleece look has one.</summary>
public sealed class Zip : FrameworkElement
{
    public const double Wide = 24;

    public Zip()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        Theme.Changed += InvalidateVisual;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!Theme.Fleece || ActualWidth < Wide) return;
        double mid = Math.Round(ActualWidth / 2), h = ActualHeight;
        var tape = Theme.Brush(0x00868B);
        var metal = Theme.Brush(0xF4EFE2);
        var thread = new Pen(Theme.Brush(0xBFECEB), 1) { DashStyle = new DashStyle([4, 3], 0) };
        dc.DrawRoundedRectangle(tape, null, new Rect(mid - 10, 0, 20, h), 3, 3);
        dc.DrawRectangle(Theme.Brush(0x1D2756), null, new Rect(mid - 5, 0, 10, h));
        dc.DrawLine(thread, new Point(mid - 7.5, 2), new Point(mid - 7.5, h));
        dc.DrawLine(thread, new Point(mid + 7.5, 2), new Point(mid + 7.5, h));
        for (int i = 0; i * 3 < h; i++) dc.DrawRectangle(metal, null, new Rect(i % 2 == 0 ? mid - 4 : mid - 1, i * 3, 5, 2));
        // The slider sits at the middle, where the hand goes to drag.
        double y = Math.Round(h / 2) - 24;
        dc.DrawRoundedRectangle(Theme.Brush(0xC9CED8), new Pen(Theme.Brush(0x7D8596), 1), new Rect(mid - 7.5, y + .5, 15, 17), 4, 4);
        dc.DrawRoundedRectangle(Theme.Brush(0xD42A78), new Pen(Theme.Brush(0x8E1650), 1), new Rect(mid - 4.5, y + 14.5, 9, 34), 4, 4);
    }
}
