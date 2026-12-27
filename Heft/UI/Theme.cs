using System.Windows;
using System.Windows.Media;
using Heft.Core;
using Microsoft.Win32;

namespace Heft.UI;

/// <summary>
/// Three looks. Dark is the plain grey one Heft starts with, and stays dark whatever Windows says. The others come in light and dark.
/// Mondrian keeps its surfaces neutral, so that colour only ever means "kind of file".
/// Fleece is a 90s fleece vest: pile, stitching and a zip.
/// </summary>
public static class Theme
{
    public static readonly string[] Looks = ["Dark", "Mondrian", "Fleece"];
    const string Saved = @"HKEY_CURRENT_USER\Software\Heft";

    public static bool Dark { get; private set; }
    public static string Look { get; private set; } = Looks[0];
    public static bool Fleece => Look == "Fleece";
    public static uint[] Fill { get; private set; } = [];
    public static event Action? Changed;

    //                                 Video     Archive   Image     Audio     Document  Code      App       Data      Other
    static readonly uint[] LightFill = [0x257de0, 0xf47230, 0x00b894, 0xf2a600, 0xee7fac, 0x008a17, 0x6a4ce2, 0xec4647, 0xc8ab7e];
    static readonly uint[] DarkFill =  [0x338ced, 0xe76624, 0x00a888, 0xd28e05, 0xe24d8b, 0x0aac23, 0x9887ef, 0xeb6263, 0xc2aa84];
    static readonly uint[] LightWool = [0x2358c9, 0xee6c2b, 0x00a19c, 0xeba41a, 0xd42a78, 0x1c6e30, 0x7a45c4, 0xc2372b, 0xbd9f70];
    static readonly uint[] DarkWool =  [0x4f83ee, 0xec7430, 0x13b3aa, 0xcc9014, 0xe84a92, 0x3f9c47, 0xa078ea, 0xd6493c, 0xc9b48f];

    static readonly (string Key, uint Light, uint Dark)[] Brushes =
    [
        ("Ground", 0xF1F3F5, 0x14161A), ("Panel", 0xFFFFFF, 0x1C1F24), ("Raised", 0xF1F3F5, 0x272B32), ("Hover", 0xF4F6F8, 0x23272D),
        ("Picked", 0xE2E7ED, 0x333943), ("Line", 0xDCE0E6, 0x2E333B), ("Ink", 0x17191D, 0xECEEF1), ("Soft", 0x5C636E, 0xA0A7B2),
        ("Bar", 0x4A5260, 0xAEB6C2), ("Track", 0xE4E8ED, 0x30353E), ("Danger", 0xC02B2D, 0xD9484A),
        ("Cap", 0xF1F3F5, 0x14161A),
    ];

    static readonly (string Key, uint Light, uint Dark)[] Greys = Array.ConvertAll<(string Key, uint Shade), (string, uint, uint)>(
    [
        ("Ground", 0x1C1C1E), ("Panel", 0x262628), ("Raised", 0x343437), ("Hover", 0x2E2E31),
        ("Picked", 0x3F3F43), ("Line", 0x3A3A3E), ("Ink", 0xF0F0F2), ("Soft", 0xB0B0B6),
        ("Bar", 0xBCBCC2), ("Track", 0x3B3B3F), ("Danger", 0xD9484A),
        ("Cap", 0x1C1C1E),
    ], c => (c.Key, c.Shade, c.Shade));

    static readonly (string Key, uint Light, uint Dark)[] Wool =
    [
        ("Ground", 0xE9DEC8, 0x1A2045), ("Panel", 0xFBF5E8, 0x232A4D), ("Raised", 0xEFE3CB, 0x313A66), ("Hover", 0xF3EAD6, 0x2B3359),
        ("Picked", 0xBCE3DE, 0x3D4785), ("Line", 0xDCCFB4, 0x3A4370), ("Ink", 0x1D2756, 0xF4ECDB), ("Soft", 0x5A5164, 0xB9BAD0),
        ("Bar", 0x00868B, 0x13B3AA), ("Track", 0xE2D6BD, 0x3A4370), ("Danger", 0xC02B2D, 0xD9484A),
        ("Cap", 0x5F3AA6, 0x43297F),
    ];

    static readonly Dictionary<string, uint> Now = [];

    static bool? _forced;

    /// <param name="force">"light" or "dark" to ignore the Windows setting. The Dark look is always dark.</param>
    /// <param name="look">One of <see cref="Looks"/> for this run only, or null for the saved one.</param>
    public static void Start(string? force, string? look)
    {
        look ??= Registry.GetValue(Saved, "Look", null) as string;
        Look = Looks.FirstOrDefault(l => l.Equals(look, StringComparison.OrdinalIgnoreCase)) ?? Looks[0];
        _forced = force switch { "light" => false, "dark" => true, _ => null };
        Apply();
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General) Application.Current?.Dispatcher.BeginInvoke(Apply);
        };
    }

    /// <summary>Changes the look and remembers it.</summary>
    public static void Choose(string look)
    {
        if (look != Look) { Look = look; Fill = []; Apply(); }
        try { Registry.SetValue(Saved, "Look", look); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { } // it still holds until Heft closes
    }

    static void Apply()
    {
        bool dark = Look == Looks[0] || (_forced ?? Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0);
        if (Fill.Length > 0 && dark == Dark) return;
        Dark = dark;
        Fill = Fleece ? dark ? DarkWool : LightWool : dark ? DarkFill : LightFill;
        var app = Application.Current;
        app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
        foreach (var (key, light, night) in Fleece ? Wool : Look == Looks[0] ? Greys : Brushes) app.Resources[key] = Brush(Now[key] = dark ? night : light);
        if (Fleece) app.Resources["Ground"] = Pile.Brush(Now["Ground"]);
        app.Resources["Stitch"] = Fleece ? Brush(dark ? 0xEBA41Au : 0xD42A78u) : System.Windows.Media.Brushes.Transparent;
        Changed?.Invoke();
    }

    public static Color Rgb(uint c) => Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c);
    public static SolidColorBrush Brush(uint c) { var b = new SolidColorBrush(Rgb(c)); b.Freeze(); return b; }
    public static uint Value(string key) => Now[key];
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
