using System.Diagnostics;

namespace Heft.Core;

public static class Shell
{
    /// <summary>Moves items to the Recycle Bin. Windows asks again before erasing anything that won't fit there.</summary>
    /// <returns>Null when the request went through, otherwise the reason.</returns>
    public static string? Recycle(nint owner, IReadOnlyList<string> paths)
    {
        const ushort allowUndo = 0x40, noConfirm = 0x10, warnIfPermanent = 0x4000;
        if (paths.Any(p => p.Length >= 260)) return "Windows can't recycle items whose full path is longer than 259 characters.";
        var op = new Native.FileOp { Hwnd = owner, Func = 3, From = string.Join('\0', paths) + "\0\0", Flags = allowUndo | noConfirm | warnIfPermanent };
        int code = Native.SHFileOperation(ref op);
        if (op.Aborted) return "Stopped before everything was moved.";
        return code == 0 ? null : "Windows couldn't move everything. Something may be open in another app or need administrator rights.";
    }

    /// <summary>Opens Disk Cleanup for one drive, such as "C:".</summary>
    public static void DiskCleanup(string drive) =>
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cleanmgr.exe"), $"/d {drive}") { UseShellExecute = true })?.Dispose();

    /// <summary>Whether a path is one of the temporary folders Windows can clear itself, or inside one.</summary>
    public static bool IsTemporary(string path) =>
        new[] { Path.GetTempPath(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp") }
            .Any(t => (path.TrimEnd('\\') + "\\").StartsWith(t.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));

    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
    public static void Reveal(string path) => Process.Start("explorer.exe", $"/select,\"{path}\"")?.Dispose();
    public static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
}

public static class Format
{
    static readonly string[] Units = ["bytes", "KB", "MB", "GB", "TB", "PB"];

    public static string Bytes(long b)
    {
        if (b < 1024) return $"{b} bytes";
        double v = b;
        int u = 0;
        while (v >= 1000 && u < Units.Length - 1) { v /= 1024; u++; }
        return v.ToString(v < 9.995 ? "0.00" : v < 99.95 ? "0.0" : "0") + " " + Units[u];
    }

    public static string Date(long fileTime) =>
        fileTime <= 0 || fileTime > 2650467743999999999 ? "" : DateTime.FromFileTimeUtc(fileTime).ToLocalTime().ToString("d MMM yyyy");

    public static string Count(long n, string one, string many) => $"{n:N0} {(n == 1 ? one : many)}";
}
