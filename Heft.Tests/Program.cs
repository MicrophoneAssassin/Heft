using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Heft.Core;

int failed = 0;
void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) failed++; }

// ---- a hand-made NTFS volume: 4 KB clusters, 1 KB records, table split in two pieces, second piece mapped only through an attribute list
{
    var img = new byte[4096 * 64];
    "NTFS    "u8.CopyTo(img.AsSpan(3));
    BinaryPrimitives.WriteUInt16LittleEndian(img.AsSpan(11), 512);
    img[13] = 8; img[48] = 4; img[64] = unchecked((byte)-10);
    long Off(int rec) => rec < 32 ? 4 * 4096 + rec * 1024 : 40 * 4096 + (rec - 32) * 1024;
    void Put(int rec, ushort flags, long owner, params byte[][] attrs)
    {
        var r = new byte[1024];
        "FILE"u8.CopyTo(r);
        void W16(int at, int v) => BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(at), (ushort)v);
        W16(4, 48); W16(6, 3); W16(20, 56); W16(22, flags);
        BinaryPrimitives.WriteInt64LittleEndian(r.AsSpan(32), owner);
        int at = 56;
        foreach (var a in attrs) { a.CopyTo(r, at); at += a.Length; }
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(at), 0xFFFFFFFF);
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(24), (uint)at + 8);
        W16(48, 7);
        for (int i = 1; i <= 2; i++) { r.AsSpan(i * 512 - 2, 2).CopyTo(r.AsSpan(48 + i * 2)); W16(i * 512 - 2, 7); }
        r.CopyTo(img, Off(rec));
    }
    byte[] Res(uint type, byte[] v, string name = "")
    {
        int vo = 24 + name.Length * 2, len = (vo + v.Length + 7) & ~7;
        var a = new byte[len];
        BitConverter.TryWriteBytes(a, type); BitConverter.TryWriteBytes(a.AsSpan(4), len);
        a[9] = (byte)name.Length; a[10] = 24; Encoding.Unicode.GetBytes(name).CopyTo(a, 24);
        BitConverter.TryWriteBytes(a.AsSpan(16), v.Length); BitConverter.TryWriteBytes(a.AsSpan(20), (ushort)vo);
        v.CopyTo(a, vo);
        return a;
    }
    byte[] Data(long size, long alloc, long packed = -1, long vcn = 0, string name = "", byte[]? runs = null)
    {
        int ro = 72 + name.Length * 2; runs ??= [0];
        var a = new byte[(ro + runs.Length + 8) & ~7];
        BitConverter.TryWriteBytes(a, 0x80u); BitConverter.TryWriteBytes(a.AsSpan(4), a.Length);
        a[8] = 1; a[9] = (byte)name.Length; a[10] = 72; Encoding.Unicode.GetBytes(name).CopyTo(a, 72);
        if (packed >= 0) BitConverter.TryWriteBytes(a.AsSpan(12), (ushort)0x8000);
        BitConverter.TryWriteBytes(a.AsSpan(16), vcn); BitConverter.TryWriteBytes(a.AsSpan(32), (ushort)ro);
        BitConverter.TryWriteBytes(a.AsSpan(40), alloc); BitConverter.TryWriteBytes(a.AsSpan(48), size); BitConverter.TryWriteBytes(a.AsSpan(64), Math.Max(0, packed));
        runs.CopyTo(a, ro);
        return a;
    }
    byte[] Name(int parent, string n, byte space = 1)
    {
        var v = new byte[66 + n.Length * 2];
        BitConverter.TryWriteBytes(v, (long)(uint)parent | (1L << 48)); v[64] = (byte)n.Length; v[65] = space;
        Encoding.Unicode.GetBytes(n).CopyTo(v, 66);
        return Res(0x30, v);
    }
    byte[] Info(uint attr = 0) { var v = new byte[48]; BitConverter.TryWriteBytes(v.AsSpan(8), 133000000000000000); BitConverter.TryWriteBytes(v.AsSpan(32), attr); return Res(0x10, v); }
    byte[] ListEntry(uint type, long vcn, long rec)
    {
        var e = new byte[32];
        BitConverter.TryWriteBytes(e, type); BitConverter.TryWriteBytes(e.AsSpan(4), (ushort)32);
        BitConverter.TryWriteBytes(e.AsSpan(8), vcn); BitConverter.TryWriteBytes(e.AsSpan(16), rec);
        return e;
    }

    // $MFT: 8 clusters at 4, then (via record 10) 2 clusters at 40
    Put(0, 1, 0, Info(), Res(0x20, [.. ListEntry(0x80, 0, 0), .. ListEntry(0x80, 8, 10)]), Name(5, "$MFT"), Data(40 * 1024, 40960, runs: [0x11, 8, 4, 0]));
    Put(10, 1, 1L << 48, Data(0, 0, vcn: 8, runs: [0x11, 2, 40, 0]));
    Put(5, 3, 0, Info(), Name(5, "."));
    Put(8, 1, 0, Info(), Name(5, "$BadClus"), Data(1L << 40, 1L << 40, name: "$Bad"));
    Put(24, 3, 0, Info(), Name(5, "folder"));
    Put(25, 1, 0, Info(), Name(24, "BIGFIL~1.MP4", 2), Name(24, "big film.mp4"), Data(1_000_000, 1_003_520));
    Put(26, 1, 0, Info(), Name(24, "tiny.txt"), Res(0x80, new byte[100]));
    Put(27, 1, 0, Info(), Name(24, "one.bin"), Name(33, "two.bin"), Data(5000, 8192));
    Put(28, 1, 0, Info(0x400000), Name(24, "cloud.jpg"), Data(9_000_000, 9_003_008, packed: 0));
    Put(29, 1, 0, Info(), Name(24, "streams.dat"), Data(4096, 4096), Data(9000, 12288, name: "extra"));
    Put(30, 0, 0, Info(), Name(24, "deleted.txt"), Data(777, 4096));
    Put(31, 1, 0, Info(), Name(24, "crowded.vhd"));
    Put(34, 1, 31 | (1L << 48), Data(50_000, 53_248));
    Put(35, 1, 31 | (1L << 48), Data(0, 0, vcn: 13));
    Put(33, 3, 0, Info(), Name(24, "deep"));   // lives in the second piece of the table
    Put(36, 1, 0, Info(), Name(30, "orphan.txt"), Data(5, 4096));

    var t = NtfsScanner.Scan((o, s) => img.AsSpan((int)o, s.Length).CopyTo(s), @"X:\", null, default);
    using (var ms = new MemoryStream()) { t.Write(new BinaryWriter(ms)); ms.Position = 0; t = FileTree.Read(new BinaryReader(ms)); }
    t.Finish();
    int N(string p) => Enumerable.Range(0, t.Count).FirstOrDefault(i => t.PathOf(i) == p, -1);
    Check("long name used, 8.3 alias ignored", N(@"X:\folder\big film.mp4") > 0 && N(@"X:\folder\BIGFIL~1.MP4") < 0);
    Check("size and space on disk", t.Size[N(@"X:\folder\big film.mp4")] == 1_000_000 && t.Disk[N(@"X:\folder\big film.mp4")] == 1_003_520);
    Check("tiny file lives in the table", t.Size[N(@"X:\folder\tiny.txt")] == 100 && t.Disk[N(@"X:\folder\tiny.txt")] == 0);
    Check("folder found through the split table", N(@"X:\folder\deep\two.bin") > 0);
    Check("hard link counted once", t.Is(N(@"X:\folder\one.bin"), NodeFlags.HardLink) ^ t.Is(N(@"X:\folder\deep\two.bin"), NodeFlags.HardLink));
    Check("cloud-only file takes no space", t.Disk[N(@"X:\folder\cloud.jpg")] == 0 && t.Is(N(@"X:\folder\cloud.jpg"), NodeFlags.CloudOnly));
    Check("alternate stream counts toward disk only", t.Size[N(@"X:\folder\streams.dat")] == 4096 && t.Disk[N(@"X:\folder\streams.dat")] == 16384);
    Check("size taken from overflow record", t.Size[N(@"X:\folder\crowded.vhd")] == 50_000 && t.Disk[N(@"X:\folder\crowded.vhd")] == 53_248);
    Check("deleted and orphaned files left out", N(@"X:\folder\deleted.txt") < 0 && !Enumerable.Range(1, t.Count - 1).Any(i => t.Name(i) == "orphan.txt"));
    Check("bad-cluster map takes no space", t.Disk[N(@"X:\$BadClus")] == 0);
    long expect = 1_003_520 + 8192 + 16384 + 53_248;
    Check("folder total", t.Disk[N(@"X:\folder")] == expect);
    int film = N(@"X:\folder\big film.mp4");
    t.Remove(film);
    Check("removal updates totals", t.Disk[N(@"X:\folder")] == expect - 1_003_520 && !t.Under(0)[film]);
}

// ---- real files, listed through Windows
{
    var dir = Path.Combine(AppContext.BaseDirectory, "sample");
    if (Directory.Exists(dir)) Directory.Delete(dir, true);
    Directory.CreateDirectory(Path.Combine(dir, "a", "b"));
    var body = new byte[300_000]; new Random(1).NextBytes(body);
    File.WriteAllBytes(Path.Combine(dir, "a", "same1.bin"), body);
    File.WriteAllBytes(Path.Combine(dir, "a", "b", "same2.bin"), body);
    body[150_000] ^= 1; // same size, same start and end, different middle
    File.WriteAllBytes(Path.Combine(dir, "a", "b", "nearly.bin"), body);
    File.WriteAllText(Path.Combine(dir, "note report.txt"), "hello");
    Process.Start(new ProcessStartInfo("cmd", $"/c mklink /H \"{dir}\\linked.bin\" \"{dir}\\a\\same1.bin\" & mklink /J \"{dir}\\loop\" \"{dir}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!.WaitForExit();
    var t = WalkScanner.Scan(dir, null, default); t.Finish();
    Check("walk totals, link counted once, junction not followed", t.Size[0] == 900_005 && t.FileCount[0] == 5);
    var g = Duplicates.Find(t, 0, 1, (_, _) => { }, default);
    Check("duplicates compare contents", g.Count == 1 && g[0].Files.Length == 2 && g[0].Files.All(f => !t.Name(f).StartsWith("nearly")));
    int Hits(string q) { var p = Query.Parse(q); return Enumerable.Range(1, t.Count - 1).Count(i => !t.IsFolder(i) && p.Matches(t, i)); }
    Check("search: words, extensions, sizes, ages, exclusions",
        Hits("report") == 1 && Hits("*.bin") == 4 && Hits(">200kb") == 4 && Hits("<1kb") == 1 && Hits("older:1d") == 0 && Hits("newer:1d") == 5
        && Hits("*.bin -nearly") == 3 && Hits("\"note report\"") == 1 && Hits("same?.*") == 2);
    Directory.Delete(Path.Combine(dir, "loop"));
}
{
    var temp = Path.GetTempPath().TrimEnd('\\');
    Check("temporary folders recognised", Shell.IsTemporary(temp) && Shell.IsTemporary(temp.ToUpperInvariant() + @"\x\y.tmp")
        && !Shell.IsTemporary(temp + "orary") && !Shell.IsTemporary(Path.GetDirectoryName(temp)!));
}
Check("sizes read naturally", Format.Bytes(1023) == "1023 bytes" && Format.Bytes(1536) == "1.50 KB" && Format.Bytes(1L << 30) == "1.00 GB");

if (args.Length > 0) { var t = WalkScanner.Scan(args[0], null, default); var sw = Stopwatch.StartNew(); t.Finish(); Console.WriteLine($"{args[0]}: {t.Count:N0} entries in {t.Elapsed.TotalSeconds:0.00}s, finish {sw.Elapsed.TotalSeconds:0.00}s, disk {Format.Bytes(t.Disk[0])}, unreadable {t.UnreadableFolders}"); }
Console.WriteLine(failed == 0 ? "all passed" : $"{failed} failed");
return failed;
