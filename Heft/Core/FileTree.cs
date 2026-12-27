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

    /// <summary>Each extra name of a hard-linked file, paired with the node that carries its size.</summary>
    public int[] LinkNode = [], LinkFirst = [];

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

    /// <summary>Whether neither this node nor any folder above it has been removed.</summary>
    public bool Alive(int n) { for (; n > 0; n = Parent[n]) if (Is(n, NodeFlags.Deleted)) return false; return true; }

    /// <summary>Whether a node is one of these or inside one.</summary>
    public bool InAny(int n, HashSet<int> nodes) { for (; ; n = Parent[n]) { if (nodes.Contains(n)) return true; if (n == 0) return false; } }

    /// <summary>Whether a file in the selection has another name outside it, so that deleting the selection won't free its space.</summary>
    public bool SharedOutside(HashSet<int> nodes)
    {
        for (int i = 0; i < LinkNode.Length; i++)
            if (InAny(LinkNode[i], nodes) != InAny(LinkFirst[i], nodes) && Alive(LinkNode[i]) && Alive(LinkFirst[i])) return true;
        return false;
    }

    public void Remove(int n) => Remove([n]);

    /// <summary>Takes nodes that no longer exist on disk out of every total above them.</summary>
    public void Remove(IEnumerable<int> nodes)
    {
        var touched = new HashSet<int>();
        void Count(int n, int sign)
        {
            for (int p = Parent[n]; ; p = Parent[p]) { Size[p] += sign * Size[n]; Disk[p] += sign * Disk[n]; touched.Add(p); if (p == 0) break; }
        }
        bool any = false;
        foreach (int n in nodes)
        {
            if (n == 0 || !Alive(n)) continue;
            any = true;
            if (!Is(n, NodeFlags.HardLink)) Count(n, -1);
            for (int p = Parent[n]; ; p = Parent[p]) { FileCount[p] -= FileCount[n]; if (p == 0) break; }
            Flags[n] |= NodeFlags.Deleted;
        }
        if (!any) return;

        // If the name that carried a file's size is gone but another remains, the space is still taken. Count it there instead.
        var heir = new Dictionary<int, int>();
        for (int i = 0; i < LinkNode.Length; i++)
        {
            if (Alive(LinkFirst[i]) || !Alive(LinkNode[i])) continue;
            if (!heir.TryGetValue(LinkFirst[i], out int now))
            {
                heir[LinkFirst[i]] = now = LinkNode[i];
                Flags[now] &= ~NodeFlags.HardLink;
                Count(now, 1);
            }
            LinkFirst[i] = now;
        }
        foreach (int p in touched) SortChildren(p);
    }

    // ---- moving a finished scan from the helper process to the window ----

    public void Write(BinaryWriter w)
    {
        w.Write(RootPath); w.Write(Count); w.Write(Names.Length); w.Write(UnreadableFolders); w.Write(Elapsed.Ticks);
        // The arrays may have spare room at the end, which the reader doesn't expect.
        Put(w, Parent, Count); Put(w, NameStart, Count); Put(w, NameLength, Count); Put(w, Names, Names.Length);
        Put(w, Size, Count); Put(w, Disk, Count); Put(w, Modified, Count); Put(w, Flags, Count);
        w.Write(LinkNode.Length); Put(w, LinkNode, LinkNode.Length); Put(w, LinkFirst, LinkNode.Length);
    }

    public static FileTree Read(BinaryReader r)
    {
        var t = new FileTree { RootPath = r.ReadString(), Count = r.ReadInt32() };
        int chars = r.ReadInt32();
        if (t.Count < 1 || chars < 0) throw Garbled();
        t.UnreadableFolders = r.ReadInt32();
        t.Elapsed = new TimeSpan(r.ReadInt64());
        t.Parent = Get<int>(r, t.Count); t.NameStart = Get<int>(r, t.Count); t.NameLength = Get<ushort>(r, t.Count);
        t.Names = Get<char>(r, chars);
        t.Size = Get<long>(r, t.Count); t.Disk = Get<long>(r, t.Count); t.Modified = Get<long>(r, t.Count);
        t.Flags = Get<NodeFlags>(r, t.Count);
        int links = r.ReadInt32();
        if (links < 0 || links > t.Count) throw Garbled();
        t.LinkNode = Get<int>(r, links); t.LinkFirst = Get<int>(r, links);
        for (int i = 0; i < t.Count; i++)
            if (t.Parent[i] < 0 || t.Parent[i] >= Math.Max(i, 1) || t.NameStart[i] < 0 || (long)t.NameStart[i] + t.NameLength[i] > chars) throw Garbled();
        for (int i = 0; i < links; i++)
            if ((uint)t.LinkNode[i] >= t.Count || (uint)t.LinkFirst[i] >= t.Count) throw Garbled();
        t.UsedFastScan = true;
        return t;
    }

    static InvalidDataException Garbled() => new("The scan helper sent something that couldn't be read.");

    const int Block = 1 << 20;

    static void Put<T>(BinaryWriter w, T[] a, int count) where T : unmanaged
    {
        var bytes = MemoryMarshal.AsBytes(a.AsSpan(0, count));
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
