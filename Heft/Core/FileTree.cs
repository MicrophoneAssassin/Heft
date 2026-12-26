using System.Runtime.InteropServices;

namespace Heft.Core;

[Flags]
public enum NodeFlags : byte
{
    None = 0, Folder = 1, HardLink = 2, System = 4, CloudOnly = 8, Deleted = 16, Unreadable = 32, Link = 64,
}

public enum SortBy { Disk, Name, Size, Files, Modified }

/// <summary>
/// Every file and folder from one scan, held as parallel arrays so millions of entries stay cheap.
/// A parent always has a lower index than its children. Node 0 is the scanned root.
/// </summary>
public sealed class FileTree
{
    public string RootPath = "";
    public int Count;
    public int[] Parent = [];
    public int[] NameStart = [];
    public ushort[] NameLength = [];
    public char[] Names = [];
    /// <summary>Logical bytes. Folders hold the total of everything inside them.</summary>
    public long[] Size = [];
    /// <summary>Bytes occupied on disk. Folders hold the total of everything inside them.</summary>
    public long[] Disk = [];
    public long[] Modified = [];
    public NodeFlags[] Flags = [];

    // Derived by Finish()
    public int[] FileCount = [];
    public int[] Ext = [];
    public List<string> Extensions = [];
    public Category[] ExtCategory = [];
    int[] _childStart = [];
    int[] _children = [];

    public bool UsedFastScan;
    public int UnreadableFolders;
    public TimeSpan Elapsed;

    public bool IsFolder(int n) => (Flags[n] & NodeFlags.Folder) != 0;
    public bool Is(int n, NodeFlags f) => (Flags[n] & f) != 0;
    public ReadOnlySpan<char> NameSpan(int n) => Names.AsSpan(NameStart[n], NameLength[n]);
    public string Name(int n) => n == 0 ? RootPath : new string(NameSpan(n));
    public ReadOnlySpan<int> Children(int n) => _children.AsSpan(_childStart[n], _childStart[n + 1] - _childStart[n]);
    public Category CategoryOf(int n) => ExtCategory[Ext[n]];

    public string PathOf(int n)
    {
        if (n == 0) return RootPath;
        var parts = new Stack<string>();
        for (; n != 0; n = Parent[n]) parts.Push(new string(NameSpan(n)));
        return RootPath.TrimEnd('\\') + "\\" + string.Join('\\', parts);
    }

    public bool IsWithin(int n, int ancestor)
    {
        while (n > ancestor) n = Parent[n];
        return n == ancestor;
    }

    /// <summary>Marks every live node at or below <paramref name="scope"/>.</summary>
    public bool[] Under(int scope)
    {
        var u = new bool[Count];
        u[scope] = true;
        for (int i = scope + 1; i < Count; i++)
            u[i] = u[Parent[i]] && (Flags[i] & NodeFlags.Deleted) == 0;
        return u;
    }

    public void Finish()
    {
        FileCount = new int[Count];
        for (int i = Count - 1; i > 0; i--)
        {
            int p = Parent[i];
            if (!IsFolder(i)) FileCount[i] = 1;
            FileCount[p] += FileCount[i];
            // Extra names for the same file take no additional space.
            if ((Flags[i] & NodeFlags.HardLink) != 0) continue;
            Size[p] += Size[i];
            Disk[p] += Disk[i];
        }

        _childStart = new int[Count + 1];
        for (int i = 1; i < Count; i++) _childStart[Parent[i] + 1]++;
        for (int i = 0; i < Count; i++) _childStart[i + 1] += _childStart[i];
        var at = new int[Count];
        Array.Copy(_childStart, at, Count);
        _children = new int[Math.Max(0, Count - 1)];
        for (int i = 1; i < Count; i++) _children[at[Parent[i]]++] = i;
        Parallel.For(0, Count, SortChildren);

        Ext = new int[Count];
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [""] = 0 };
        var lookup = map.GetAlternateLookup<ReadOnlySpan<char>>();
        Extensions = [""];
        for (int i = 1; i < Count; i++)
        {
            if (IsFolder(i)) continue;
            var name = NameSpan(i);
            int dot = name.LastIndexOf('.');
            if (dot < 0 || dot == name.Length - 1 || name.Length - dot > 16) continue;
            var ext = name[(dot + 1)..];
            if (!lookup.TryGetValue(ext, out int id))
            {
                id = Extensions.Count;
                var s = ext.ToString().ToLowerInvariant();
                map[s] = id;
                Extensions.Add(s);
            }
            Ext[i] = id;
        }
        ExtCategory = Extensions.Select(Categories.Of).ToArray();
    }

    void SortChildren(int n)
    {
        int len = _childStart[n + 1] - _childStart[n];
        if (len > 1) _children.AsSpan(_childStart[n], len).Sort(new BySize(this));
    }

    readonly struct BySize(FileTree t) : IComparer<int>
    {
        public int Compare(int a, int b)
        {
            int c = t.Disk[b].CompareTo(t.Disk[a]);
            if (c == 0) c = t.Size[b].CompareTo(t.Size[a]);
            return c != 0 ? c : a.CompareTo(b);
        }
    }

    public Comparison<int> Comparer(SortBy by, bool descending)
    {
        int s = descending ? -1 : 1;
        int Named(int a, int b) => NameSpan(a).CompareTo(NameSpan(b), StringComparison.OrdinalIgnoreCase);
        return by switch
        {
            SortBy.Name => (a, b) => s * Named(a, b),
            SortBy.Size => (a, b) => Size[a] != Size[b] ? s * Size[a].CompareTo(Size[b]) : a.CompareTo(b),
            SortBy.Files => (a, b) => FileCount[a] != FileCount[b] ? s * FileCount[a].CompareTo(FileCount[b]) : a.CompareTo(b),
            SortBy.Modified => (a, b) => Modified[a] != Modified[b] ? s * Modified[a].CompareTo(Modified[b]) : a.CompareTo(b),
            _ => (a, b) => Disk[a] != Disk[b] ? s * Disk[a].CompareTo(Disk[b]) : a.CompareTo(b),
        };
    }

    /// <summary>Takes a node that no longer exists on disk out of every total above it.</summary>
    public void Remove(int n)
    {
        if (n == 0 || Is(n, NodeFlags.Deleted)) return;
        for (int p = Parent[n]; ; p = Parent[p])
        {
            if (!Is(n, NodeFlags.HardLink)) { Size[p] -= Size[n]; Disk[p] -= Disk[n]; }
            FileCount[p] -= FileCount[n];
            if (p == 0) break;
        }
        Flags[n] |= NodeFlags.Deleted;
        for (int p = Parent[n]; ; p = Parent[p]) { SortChildren(p); if (p == 0) break; }
    }

    // ---- moving a finished scan from the helper process to the window ----

    public void Write(BinaryWriter w)
    {
        w.Write(RootPath); w.Write(Count); w.Write(Names.Length); w.Write(UnreadableFolders); w.Write(Elapsed.Ticks);
        Put(w, Parent); Put(w, NameStart); Put(w, NameLength); Put(w, Names);
        Put(w, Size); Put(w, Disk); Put(w, Modified); Put(w, Flags);
    }

    public static FileTree Read(BinaryReader r)
    {
        var t = new FileTree { RootPath = r.ReadString(), Count = r.ReadInt32() };
        int chars = r.ReadInt32();
        t.UnreadableFolders = r.ReadInt32();
        t.Elapsed = new TimeSpan(r.ReadInt64());
        t.Parent = Get<int>(r, t.Count); t.NameStart = Get<int>(r, t.Count); t.NameLength = Get<ushort>(r, t.Count);
        t.Names = Get<char>(r, chars);
        t.Size = Get<long>(r, t.Count); t.Disk = Get<long>(r, t.Count); t.Modified = Get<long>(r, t.Count);
        t.Flags = Get<NodeFlags>(r, t.Count);
        t.UsedFastScan = true;
        return t;
    }

    const int Block = 1 << 20;

    static void Put<T>(BinaryWriter w, T[] a) where T : unmanaged
    {
        var bytes = MemoryMarshal.AsBytes(a.AsSpan());
        for (; bytes.Length > 0; bytes = bytes[Math.Min(Block, bytes.Length)..])
            w.Write(bytes[..Math.Min(Block, bytes.Length)]);
    }

    static T[] Get<T>(BinaryReader r, int n) where T : unmanaged
    {
        var a = new T[n];
        var bytes = MemoryMarshal.AsBytes(a.AsSpan());
        while (bytes.Length > 0)
        {
            int got = r.Read(bytes[..Math.Min(Block, bytes.Length)]);
            if (got == 0) throw new EndOfStreamException();
            bytes = bytes[got..];
        }
        return a;
    }
}
