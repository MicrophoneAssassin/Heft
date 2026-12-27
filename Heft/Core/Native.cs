using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Heft.Core;

static unsafe partial class Native
{
    public const uint GenericRead = 0x80000000, ListDirectory = 1, ShareAll = 7, OpenExisting = 3, ReadAttributes = 0x80, OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000;

    /// <summary>The form of a path that Windows takes literally, so "a.txt." isn't quietly read as "a.txt".</summary>
    public static string Exact(string path) =>
        path.StartsWith(@"\\?\") ? path : path.StartsWith(@"\\") ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;

    [LibraryImport("kernel32", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint sa, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ReadFile(SafeFileHandle h, byte* buffer, int count, out int read, NativeOverlapped* at);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetFileInformationByHandleEx(SafeFileHandle h, int infoClass, byte* buffer, int size);

    [LibraryImport("dwmapi")]
    public static partial int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    [LibraryImport("user32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);

    [DllImport("user32")] public static extern bool GetWindowRect(nint hwnd, out Rect r);
    public delegate bool MonitorProc(nint monitor, nint dc, nint rect, nint data);
    [DllImport("user32")] public static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorProc proc, nint data);
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] public struct MonitorInfo { public int Size; public Rect Bounds, Work; public uint Flags; }
    [DllImport("user32", EntryPoint = "GetMonitorInfoW")] public static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct FileOp
    {
        public nint Hwnd; public uint Func;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        [MarshalAs(UnmanagedType.LPWStr)] public string? To;
        public ushort Flags; [MarshalAs(UnmanagedType.Bool)] public bool Aborted; public nint Mappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Title;
    }
    [DllImport("shell32", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)] public static extern int SHFileOperation(ref FileOp op);
}
