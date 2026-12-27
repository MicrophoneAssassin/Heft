using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Heft.Core;

/// <summary>Lists folders through Windows. Works for any folder or drive and needs no special rights.</summary>
public static class WalkScanner
{
    sealed class Builder
    {
        public int Count, Chars;
        public int[] Parent = new int[1 << 16], NameStart = new int[1 << 16];
        public ushort[] NameLength = new ushort[1 << 16];
        public char[] Names = new char[1 << 20];
        public long[] Size = new long[1 << 16], Disk = new long[1 << 16], Modified = new long[1 << 16], Id = new long[1 << 16];
        public NodeFlags[] Flags = new NodeFlags[1 << 16];

        public int Add(int parent, ReadOnlySpan<char> name, long size, long disk, long time, long id, NodeFlags f)
        {
            if (Count == Parent.Length)
            {
                int n = Count * 2;
                Array.Resize(ref Parent, n); Array.Resize(ref NameStart, n); Array.Resize(ref NameLength, n); Array.Resize(ref Size, n);
                Array.Resize(ref Disk, n); Array.Resize(ref Modified, n); Array.Resize(ref Id, n); Array.Resize(ref Flags, n);
            }
            if (Chars + name.Length > Names.Length) Array.Resize(ref Names, Names.Length * 2);
            name.CopyTo(Names.AsSpan(Chars));
            (Parent[Count], NameStart[Count], NameLength[Count]) = (parent, Chars, (ushort)name.Length);
            (Size[Count], Disk[Count], Modified[Count], Id[Count], Flags[Count]) = (size, disk, time, id, f);
            Chars += name.Length;
            return Count++;
        }
    }

    record struct Entry(string Name, long Size, long Disk, long Time, long Id, NodeFlags Flags, bool Enter);

    const uint AttrDirectory = 0x10, AttrReparse = 0x400, AttrOffline = 0x1000, AttrRecall = 0x400000, NameSurrogate = 0x20000000;

    /// <param name="progress">Called with files found and bytes on disk so far.</param>
    public static FileTree Scan(string root, Action<long, long>? progress, CancellationToken stop, int threads = 12)
    {
        var clock = Stopwatch.StartNew();
        root = Path.GetFullPath(root);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"{root} can't be found.");
        var b = new Builder();
        b.Add(0, "", 0, 0, 0, 0, NodeFlags.Folder);
        var queue = new ConcurrentStack<(int Node, string Path)>();
        queue.Push((0, root));
        int pending = 1, unreadable = 0;
        long files = 0, bytes = 0;

        void Work()
        {
            var buffer = new byte[64 << 10];
            var entries = new List<Entry>();
            var spin = new SpinWait();
            while (Volatile.Read(ref pending) > 0 && !stop.IsCancellationRequested)
            {
                if (!queue.TryPop(out var job)) { spin.SpinOnce(); continue; }
                spin.Reset();
                try
                {
                    entries.Clear();
                    bool ok = List(job.Path, buffer, entries);
                    long f = 0, d = 0;
                    var enter = new List<(int, string)>();
                    lock (b)
                    {
                        if (!ok) { b.Flags[job.Node] |= NodeFlags.Unreadable; unreadable++; }
                        foreach (var e in entries)
                        {
                            int node = b.Add(job.Node, e.Name, e.Size, e.Disk, e.Time, e.Id, e.Flags);
                            if (e.Enter) enter.Add((node, Path.Join(job.Path, e.Name)));
                            else if ((e.Flags & NodeFlags.Folder) == 0) { f++; d += e.Disk; }
                        }
                    }
                    if (enter.Count > 0) { Interlocked.Add(ref pending, enter.Count); queue.PushRange(enter.ToArray()); }
                    progress?.Invoke(Interlocked.Add(ref files, f), Interlocked.Add(ref bytes, d));
                }
                finally { Interlocked.Decrement(ref pending); }
            }
        }

        var workers = Enumerable.Range(0, Math.Clamp(Environment.ProcessorCount, 1, threads))
            .Select(_ => Task.Factory.StartNew(Work, TaskCreationOptions.LongRunning)).ToArray();
        Task.WaitAll(workers);
        stop.ThrowIfCancellationRequested();

        var (linkNode, linkFirst) = MarkHardLinks(b, root);
        return new FileTree
        {
            RootPath = root, Count = b.Count, Parent = b.Parent, NameStart = b.NameStart, NameLength = b.NameLength, Names = b.Names,
            Size = b.Size, Disk = b.Disk, Modified = b.Modified, Flags = b.Flags, LinkNode = linkNode, LinkFirst = linkFirst, UnreadableFolders = unreadable, Elapsed = clock.Elapsed,
        };
    }

    static (int[], int[]) MarkHardLinks(Builder b, string root)
    {
        // Only NTFS promises that equal ids mean the same file.
        try { if (root.StartsWith(@"\\") || new DriveInfo(root).DriveFormat != "NTFS") return ([], []); }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return ([], []); }
        var seen = new Dictionary<long, int>(b.Count);
        List<int> node = [], first = [];
        for (int i = 1; i < b.Count; i++)
            if ((b.Flags[i] & NodeFlags.Folder) == 0 && b.Id[i] != 0 && !seen.TryAdd(b.Id[i], i)) { b.Flags[i] |= NodeFlags.HardLink; node.Add(i); first.Add(seen[b.Id[i]]); }
        return (node.ToArray(), first.ToArray());
    }

    static unsafe bool List(string path, byte[] buffer, List<Entry> into)
    {
        using var h = Native.CreateFile(Native.Exact(path), Native.ListDirectory, Native.ShareAll, 0, Native.OpenExisting, Native.BackupSemantics, 0);
        if (h.IsInvalid) return false;
        const int FileIdBothDirectoryInfo = 10, NoMoreFiles = 18, FileNotFound = 2;
        fixed (byte* p = buffer)
        {
            for (bool first = true; ; first = false)
            {
                if (!Native.GetFileInformationByHandleEx(h, FileIdBothDirectoryInfo, p, buffer.Length))
                {
                    int error = Marshal.GetLastPInvokeError();
                    if (error is NoMoreFiles or FileNotFound) return true;
                    return first && error != 5 && ListSimply(path, into);
                }
                for (byte* e = p; ; e += *(uint*)e)
                {
                    var name = new ReadOnlySpan<char>(e + 104, (int)(*(uint*)(e + 60) / 2));
                    if (name is not ("." or ".."))
                    {
                        uint a = *(uint*)(e + 56);
                        // For reparse points this field carries the tag. Junctions and symlinks lead elsewhere, so don't follow them.
                        bool leads = (a & AttrReparse) != 0 && (*(uint*)(e + 64) & NameSurrogate) != 0;
                        into.Add(Make(name.ToString(), a, *(long*)(e + 40), *(long*)(e + 48), *(long*)(e + 24), *(long*)(e + 96), leads));
                    }
                    if (*(uint*)e == 0) break;
                }
            }
        }
    }

    static Entry Make(string name, uint a, long size, long disk, long time, long id, bool leads)
    {
        bool folder = (a & AttrDirectory) != 0;
        var f = folder ? NodeFlags.Folder : NodeFlags.None;
        if (leads) f |= NodeFlags.Link;
        if (!folder && (a & (AttrRecall | AttrOffline)) != 0) f |= NodeFlags.CloudOnly;
        return new(name, folder ? 0 : size, folder ? 0 : disk, time, id, f, folder && !leads);
    }

    /// <summary>For network shares and devices that don't answer the detailed query.</summary>
    static bool ListSimply(string path, List<Entry> into)
    {
        try
        {
            foreach (var i in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                long size = i is FileInfo f ? f.Length : 0;
                into.Add(Make(i.Name, (uint)i.Attributes, size, size, i.LastWriteTimeUtc.ToFileTimeUtc(), 0, i.LinkTarget != null));
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
