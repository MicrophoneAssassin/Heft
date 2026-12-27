using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Heft.Core;

/// <summary>Reads the NTFS Master File Table straight from the volume. Needs administrator rights.</summary>
public static class NtfsScanner
{
    /// <summary>Fills the buffer from an absolute byte offset. Must be safe to call from several threads.</summary>
    public delegate void ReadAt(long offset, Span<byte> into);

    public static unsafe FileTree ScanDrive(char letter, Action<double>? progress, CancellationToken stop)
    {
        using var h = Native.CreateFile($@"\\.\{letter}:", Native.GenericRead, Native.ShareAll, 0, Native.OpenExisting, 0, 0);
        if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return Scan((offset, into) =>
        {
            while (into.Length > 0)
            {
                var at = new NativeOverlapped { OffsetLow = (int)offset, OffsetHigh = (int)(offset >> 32) };
                int got;
                fixed (byte* p = into)
                    if (!Native.ReadFile(h, p, into.Length, out got, &at)) throw new Win32Exception(Marshal.GetLastPInvokeError());
                if (got == 0) throw new EndOfStreamException();
                into = into[got..];
                offset += got;
            }
        }, $@"{letter}:\", progress, stop);
    }

    readonly record struct Run(long Vcn, long Lcn, long Length);
    record struct NameLink(int Record, int Parent, int Start, ushort Length);

    sealed class Chunk { public readonly List<NameLink> Links = new(8192); public char[] Text = new char[1 << 17]; public int TextLength; }

    const int RootRecord = 5, BadClusRecord = 8, FirstUserRecord = 24;
    const uint AttrRecall = 0x400000, AttrOffline = 0x1000, AttrReparse = 0x400, NameSurrogate = 0x20000000;

    public static FileTree Scan(ReadAt read, string rootPath, Action<double>? progress, CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        var boot = new byte[4096];
        read(0, boot);
        if (!boot.AsSpan(3, 8).SequenceEqual("NTFS    "u8)) throw new InvalidDataException("This drive isn't formatted as NTFS.");
        int sector = U16(boot, 11);
        int perCluster = boot[13] > 128 ? 1 << (256 - boot[13]) : boot[13];
        long cluster = (long)sector * perCluster;
        int recSize = (sbyte)boot[64] < 0 ? 1 << -(sbyte)boot[64] : (int)(boot[64] * cluster);

        // The table describes itself: record 0 says where the rest of it lives.
        var rec0 = new byte[recSize];
        read(I64(boot, 48) * cluster, rec0);
        if (!FixUp(rec0)) throw new InvalidDataException("The drive's file table couldn't be read.");
        var runs = new List<Run>();
        long mftBytes = 0;
        byte[]? list = null;
        foreach (var (off, type) in Attributes(rec0))
        {
            if (type == 0x80 && rec0[off + 9] == 0) { mftBytes = I64(rec0, off + 48); AddRuns(rec0, off, runs); }
            if (type == 0x20) list = ReadWhole(read, rec0, off, cluster);
        }
        if (list != null) AddListedRuns(read, list, runs, recSize, cluster);
        if (runs.Count == 0) throw new InvalidDataException("The drive's file table couldn't be read.");

        int total = checked((int)(mftBytes / recSize));
        var size = new long[total];
        var disk = new long[total];
        var time = new long[total];
        var attrs = new uint[total];
        var state = new byte[total]; // 1 = in use, 2 = folder
        var leads = new bool[total]; // a junction or symlink, rather than a cloud or compressed file

        int perChunk = (4 << 20) / recSize;
        int chunks = (total + perChunk - 1) / perChunk;
        var parsed = new Chunk[chunks];
        int done = 0;
        Parallel.For(0, chunks, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 8), CancellationToken = stop },
            () => new byte[perChunk * recSize],
            (c, _, buf) =>
            {
                int first = c * perChunk, n = Math.Min(perChunk, total - first);
                ReadMft(read, runs, (long)first * recSize, buf.AsSpan(0, n * recSize), cluster);
                var outp = parsed[c] = new Chunk();
                for (int i = 0; i < n; i++)
                    ParseRecord(buf.AsSpan(i * recSize, recSize), first + i, outp, size, disk, time, attrs, state, leads);
                progress?.Invoke((double)Interlocked.Increment(ref done) / chunks);
                return buf;
            }, _ => { });

        var tree = Assemble(parsed, size, disk, time, attrs, state, leads, rootPath);
        tree.Elapsed = clock.Elapsed;
        return tree;
    }

    static void ParseRecord(Span<byte> r, int number, Chunk c, long[] size, long[] disk, long[] time, uint[] attrs, byte[] state, bool[] leads)
    {
        if (U32(r, 0) != 0x454C4946 || (U16(r, 22) & 1) == 0 || !FixUp(r)) return;
        // A crowded file spills into extra records that point back to its main one.
        long owner = I64(r, 32) & 0xFFFFFFFFFFFF;
        int id = owner == 0 ? number : (int)Math.Min(owner, int.MaxValue);
        if (id >= size.Length) return;
        if (owner == 0) state[id] = (byte)(1 | (U16(r, 22) & 2));

        int used = (int)Math.Min(U32(r, 24), (uint)r.Length);
        for (int off = U16(r, 20); off + 24 <= used;)
        {
            uint type = U32(r, off);
            if (type == 0xFFFFFFFF) break;
            int len = (int)U32(r, off + 4);
            if (len < 24 || len > used - off) break;
            var a = r.Slice(off, len);
            bool resident = a[8] == 0;
            if (resident && type is 0x10 or 0x30)
            {
                int vo = U16(a, 20), vl = (int)U32(a, 16);
                if (vo + (long)vl <= len && vl >= 0)
                {
                    var v = a.Slice(vo, vl);
                    if (type == 0x10 && vl >= 36) { time[id] = I64(v, 8); attrs[id] = U32(v, 32); }
                    else if (type == 0x30 && vl >= 66 && v[65] != 2 && 66 + v[64] * 2 <= vl) // 2 = DOS 8.3 alias
                        AddName(c, id, (int)Math.Min(I64(v, 0) & 0xFFFFFFFFFFFF, int.MaxValue), MemoryMarshal.Cast<byte, char>(v.Slice(66, v[64] * 2)));
                }
            }
            else if (type == 0xC0) // the tag says what kind of reparse point this is; one kept elsewhere is assumed to lead away
                leads[id] = !resident || U16(a, 20) + 4 > len || (U32(a, U16(a, 20)) & NameSurrogate) != 0;
            else if (type == 0x80)
            {
                bool named = a[9] != 0;
                if (resident) { if (!named) size[id] = U32(a, 16); }
                else if (len >= 64 && I64(a, 16) == 0 && !(named && id == BadClusRecord))
                {
                    if (!named) size[id] = I64(a, 48);
                    // Compressed and sparse streams record what they really occupy separately.
                    bool packed = (U16(a, 12) & 0x80FF) != 0 && len >= 72;
                    Interlocked.Add(ref disk[id], I64(a, packed ? 64 : 40));
                }
            }
            off += len;
        }
    }

    static void AddName(Chunk c, int id, int parent, ReadOnlySpan<char> name)
    {
        if (c.TextLength + name.Length > c.Text.Length) Array.Resize(ref c.Text, c.Text.Length * 2);
        name.CopyTo(c.Text.AsSpan(c.TextLength));
        c.Links.Add(new(id, parent, c.TextLength, (ushort)name.Length));
        c.TextLength += name.Length;
    }

    static FileTree Assemble(Chunk[] parsed, long[] size, long[] disk, long[] time, uint[] attrs, byte[] state, bool[] leads, string rootPath)
    {
        int links = parsed.Sum(p => p.Links.Count);
        var names = new char[parsed.Sum(p => (long)p.TextLength)];
        var all = new NameLink[links];
        int n = 0, t = 0;
        foreach (var p in parsed)
        {
            p.Text.AsSpan(0, p.TextLength).CopyTo(names.AsSpan(t));
            foreach (var l in p.Links) all[n++] = l with { Start = l.Start + t };
            t += p.TextLength;
        }

        // Group names by parent folder, then walk down from the root. Anything unreachable is dropped.
        var start = new int[size.Length + 1];
        bool Usable(in NameLink l) => l.Parent < size.Length && l.Record != RootRecord && state[l.Record] != 0 && (state[l.Parent] & 2) != 0;
        foreach (ref var l in all.AsSpan()) if (Usable(l)) start[l.Parent + 1]++;
        for (int i = 0; i < size.Length; i++) start[i + 1] += start[i];
        var at = start.AsSpan(0, size.Length).ToArray();
        var order = new int[start[^1]];
        for (int i = 0; i < all.Length; i++) if (Usable(all[i])) order[at[all[i].Parent]++] = i;

        var tree = new FileTree
        {
            RootPath = rootPath, Names = names, UsedFastScan = true,
            Parent = new int[order.Length + 1], NameStart = new int[order.Length + 1], NameLength = new ushort[order.Length + 1],
            Size = new long[order.Length + 1], Disk = new long[order.Length + 1], Modified = new long[order.Length + 1], Flags = new NodeFlags[order.Length + 1],
        };
        var record = new int[order.Length + 1];
        var seen = new int[size.Length]; // the node that first used each record
        List<int> linkNode = [], linkFirst = [];
        record[0] = RootRecord;
        tree.Modified[0] = time[RootRecord];
        tree.Flags[0] = NodeFlags.Folder;
        int count = 1;
        for (int node = 0; node < count; node++)
        {
            if (!tree.IsFolder(node)) continue;
            int rec = record[node];
            for (int i = start[rec]; i < start[rec + 1]; i++)
            {
                var l = all[order[i]];
                bool folder = (state[l.Record] & 2) != 0;
                int first = seen[l.Record];
                if (folder && first != 0) continue;
                var f = folder ? NodeFlags.Folder : NodeFlags.None;
                if (first == 0) seen[l.Record] = count;
                else { f |= NodeFlags.HardLink; linkNode.Add(count); linkFirst.Add(first); }
                if (l.Record < FirstUserRecord || tree.Is(node, NodeFlags.System)) f |= NodeFlags.System;
                uint a = attrs[l.Record];
                if (!folder && (a & (AttrRecall | AttrOffline)) != 0) f |= NodeFlags.CloudOnly;
                if ((a & AttrReparse) != 0 && leads[l.Record]) f |= NodeFlags.Link;
                record[count] = l.Record;
                tree.Parent[count] = node;
                tree.NameStart[count] = l.Start;
                tree.NameLength[count] = l.Length;
                if (!folder) { tree.Size[count] = size[l.Record]; tree.Disk[count] = disk[l.Record]; }
                tree.Modified[count] = time[l.Record];
                tree.Flags[count++] = f;
            }
        }
        tree.Count = count;
        (tree.LinkNode, tree.LinkFirst) = (linkNode.ToArray(), linkFirst.ToArray());
        return tree;
    }

    // ---- on-disk structures ----

    static bool FixUp(Span<byte> r)
    {
        // The last two bytes of every 512-byte stride are swapped out so torn writes can be spotted.
        int off = U16(r, 4), n = U16(r, 6);
        if (n < 1 || off + n * 2 > r.Length || (n - 1) * 512 > r.Length) return false;
        ushort check = U16(r, off);
        for (int i = 1; i < n; i++)
        {
            int end = i * 512 - 2;
            if (U16(r, end) != check) return false;
            r.Slice(off + i * 2, 2).CopyTo(r[end..]);
        }
        return true;
    }

    static List<(int Offset, uint Type)> Attributes(byte[] r)
    {
        var found = new List<(int, uint)>();
        int used = (int)Math.Min(U32(r, 24), (uint)r.Length);
        for (int off = U16(r, 20); off + 24 <= used;)
        {
            uint type = U32(r, off);
            int len = (int)U32(r, off + 4);
            if (type == 0xFFFFFFFF || len < 24 || len > used - off) break;
            found.Add((off, type));
            off += len;
        }
        return found;
    }

    static void AddRuns(byte[] r, int attr, List<Run> runs)
    {
        int p = attr + U16(r, attr + 32), end = attr + (int)U32(r, attr + 4);
        long vcn = I64(r, attr + 16), lcn = 0;
        while (p < end && r[p] != 0)
        {
            int lenBytes = r[p] & 15, offBytes = r[p] >> 4;
            if (lenBytes > 8 || offBytes > 8 || ++p + lenBytes + offBytes > end) break;
            long length = Little(r.AsSpan(p, lenBytes), false);
            p += lenBytes;
            lcn += Little(r.AsSpan(p, offBytes), true);
            p += offBytes;
            runs.Add(new(vcn, offBytes == 0 ? -1 : lcn, length));
            vcn += length;
        }
    }

    static byte[] ReadWhole(ReadAt read, byte[] r, int attr, long cluster)
    {
        if (r[attr + 8] == 0) return r.AsSpan(attr + U16(r, attr + 20), (int)U32(r, attr + 16)).ToArray();
        var runs = new List<Run>();
        AddRuns(r, attr, runs);
        var all = new byte[I64(r, attr + 40)];
        ReadMft(read, runs, 0, all, cluster);
        return all[..(int)I64(r, attr + 48)];
    }

    static void AddListedRuns(ReadAt read, byte[] list, List<Run> runs, int recSize, long cluster)
    {
        // A badly fragmented table keeps the rest of its own map in further records.
        for (int p = 0; p + 26 <= list.Length;)
        {
            int len = U16(list, p + 4);
            if (len < 26) break;
            long rec = I64(list, p + 16) & 0xFFFFFFFFFFFF;
            if (U32(list, p) == 0x80 && list[p + 6] == 0 && rec != 0)
            {
                var ext = new byte[recSize];
                ReadMft(read, runs, rec * recSize, ext, cluster);
                if (FixUp(ext))
                    foreach (var (off, type) in Attributes(ext))
                        if (type == 0x80 && ext[off + 9] == 0 && !runs.Exists(x => x.Vcn == I64(ext, off + 16))) AddRuns(ext, off, runs);
            }
            p += len;
        }
        runs.Sort((a, b) => a.Vcn.CompareTo(b.Vcn));
    }

    static void ReadMft(ReadAt read, List<Run> runs, long offset, Span<byte> into, long cluster)
    {
        foreach (var run in runs)
        {
            if (into.Length == 0) return;
            long from = run.Vcn * cluster, to = from + run.Length * cluster;
            if (offset < from || offset >= to) continue;
            int n = (int)Math.Min(into.Length, to - offset);
            if (run.Lcn < 0) into[..n].Clear(); else read(run.Lcn * cluster + (offset - from), into[..n]);
            into = into[n..];
            offset += n;
        }
        if (into.Length > 0) throw new InvalidDataException("Part of the drive's file table couldn't be found.");
    }

    static long Little(ReadOnlySpan<byte> b, bool signed)
    {
        long v = 0;
        for (int i = 0; i < b.Length; i++) v |= (long)b[i] << (8 * i);
        if (signed && b.Length is > 0 and < 8 && (b[^1] & 0x80) != 0) v |= -1L << (8 * b.Length);
        return v;
    }

    static ushort U16(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt16LittleEndian(b[at..]);
    static uint U32(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);
    static long I64(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadInt64LittleEndian(b[at..]);
}
