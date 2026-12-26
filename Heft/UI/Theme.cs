using System.Windows;
using System.Windows.Media;
using Heft.Core;
using Microsoft.Win32;

namespace Heft.UI;

/// <summary>Neutral surfaces, so that colour in the window only ever means "kind of file".</summary>
public static class Theme
{
    public static bool Dark { get; private set; }
    public static uint[] Fill { get; private set; } = [];
    public static event Action? Changed;

    //                                 Video     Archive   Image     Audio     Document  Code      App       Data      Other
    static readonly uint[] LightFill = [0x257de0, 0xf47230, 0x00b894, 0xf2a600, 0xee7fac, 0x008a17, 0x6a4ce2, 0xec4647, 0x9aa1ac];
    static readonly uint[] DarkFill =  [0x338ced, 0xe76624, 0x00a888, 0xd28e05, 0xe24d8b, 0x0aac23, 0x9887ef, 0xeb6263, 0x6c737e];

    static readonly (string Key, uint Light, uint Dark)[] Brushes =
    [
        ("Ground", 0xF1F3F5, 0x14161A), ("Panel", 0xFFFFFF, 0x1C1F24), ("Raised", 0xF1F3F5, 0x272B32), ("Hover", 0xF4F6F8, 0x23272D),
        ("Picked", 0xE2E7ED, 0x333943), ("Line", 0xDCE0E6, 0x2E333B), ("Ink", 0x17191D, 0xECEEF1), ("Soft", 0x5C636E, 0xA0A7B2),
        ("Bar", 0x4A5260, 0xAEB6C2), ("Track", 0xE4E8ED, 0x30353E), ("Danger", 0xC02B2D, 0xD9484A),
    ];

    static bool? _forced;

    /// <param name="force">"light" or "dark" to ignore the Windows setting.</param>
    public static void Start(string? force)
    {
        _forced = force switch { "light" => false, "dark" => true, _ => null };
        Apply();
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General) Application.Current?.Dispatcher.BeginInvoke(Apply);
        };
    }

    static void Apply()
    {
        bool dark = _forced ?? Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
        if (Fill.Length > 0 && dark == Dark) return;
        Dark = dark;
        Fill = dark ? DarkFill : LightFill;
        var app = Application.Current;
        app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
        foreach (var (key, light, night) in Brushes) app.Resources[key] = Brush(dark ? night : light);
        Changed?.Invoke();
    }

    public static Color Rgb(uint c) => Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c);
    public static SolidColorBrush Brush(uint c) { var b = new SolidColorBrush(Rgb(c)); b.Freeze(); return b; }
    public static uint Value(string key) { var c = ((SolidColorBrush)Application.Current.Resources[key]).Color; return (uint)(c.R << 16 | c.G << 8 | c.B); }
    public static SolidColorBrush Of(Category c) => Brush(Fill[(int)c]);

    public static uint Mix(uint a, uint b, double t)
    {
        uint Part(int s) => (uint)(((a >> s) & 255) * (1 - t) + ((b >> s) & 255) * t + 0.5) << s;
        return Part(16) | Part(8) | Part(0);
    }

    public static double Luminance(uint c)
    {
        static double L(uint v) { double x = v / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        return 0.2126 * L(c >> 16 & 255) + 0.7152 * L(c >> 8 & 255) + 0.0722 * L(c & 255);
    }
}
