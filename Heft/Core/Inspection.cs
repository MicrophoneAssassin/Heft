using System.Runtime.InteropServices;

namespace Heft.Core;

/// <summary>What is at a path right now, asked of Windows by its exact name. Never opens the contents, so cloud files stay in the cloud.</summary>
public readonly record struct Probe(Probe.State Is, bool Folder, bool Link, bool CloudOnly, long Size, long Disk, long Modified, int Names, UInt128 Id)
{
    /// <summary>Unknown means Windows wouldn't say, which is not the same as gone.</summary>
    public enum State { There, Gone, Unknown }

    public static unsafe Probe At(string path)
    {
        const uint directory = 0x10, reparse = 0x400, offline = 0x1000, recall = 0x400000, surrogate = 0x20000000;
        const int basicInfo = 0, standardInfo = 1, tagInfo = 9, idInfo = 18;
        using var h = Native.CreateFile(Native.Exact(path), Native.ReadAttributes, Native.ShareAll, 0, Native.OpenExisting, Native.BackupSemantics | Native.OpenReparsePoint, 0);
        if (h.IsInvalid)
        {
            // An unplugged drive makes every path look missing.
            bool missing = Marshal.GetLastPInvokeError() is 2 or 3 && Directory.Exists(Path.GetPathRoot(path));
            return new() { Is = missing ? State.Gone : State.Unknown };
        }
        byte* b = stackalloc byte[40], s = stackalloc byte[24], t = stackalloc byte[8], id = stackalloc byte[24];
        if (!Native.GetFileInformationByHandleEx(h, basicInfo, b, 40) || !Native.GetFileInformationByHandleEx(h, standardInfo, s, 24)) return new() { Is = State.Unknown };
        uint a = *(uint*)(b + 32);
        bool link = (a & reparse) != 0 && (!Native.GetFileInformationByHandleEx(h, tagInfo, t, 8) || (*(uint*)(t + 4) & surrogate) != 0);
        bool folder = (a & directory) != 0;
        var number = Native.GetFileInformationByHandleEx(h, idInfo, id, 24) ? *(UInt128*)(id + 8) : 0;
        return new(State.There, folder, link, !folder && (a & (offline | recall)) != 0, folder ? 0 : *(long*)(s + 8), folder ? 0 : *(long*)s, *(long*)(b + 16), *(int*)(s + 16), number);
    }
}

/// <summary>A fresh look at a selection just before it is deleted, because the scan it was picked from may be out of date.</summary>
public sealed class Inspection
{
    public long Disk, Files;
    public int CloudOnly, Unreadable;
    /// <summary>Whether a selected file has more names than were selected, so its space stays in use.</summary>
    public bool Shared;
    /// <summary>Positions of the paths that no longer exist, and of those Windows won't describe.</summary>
    public readonly List<int> Gone = [], Unknown = [];
    public readonly Dictionary<int, (Probe Now, long Files, long Size)> Items = [];
    /// <summary>Two looks with the same print found the same files with the same sizes and dates.</summary>
    public ulong Print;

    public static Inspection Of(IReadOnlyList<string> paths, CancellationToken stop)
    {
        var all = new Inspection();
        var names = new Dictionary<UInt128, int>();
        for (int i = 0; i < paths.Count; i++)
        {
            stop.ThrowIfCancellationRequested();
            var p = Probe.At(paths[i]);
            if (p.Is == Probe.State.Gone) { all.Gone.Add(i); continue; }
            if (p.Is == Probe.State.Unknown) { all.Unknown.Add(i); continue; }
            ulong print = Mix(Mix(Mix((ulong)i, p.Id.GetHashCode()), p.Folder ? 1 : 0), p.Link ? 1 : 0);
            long files = p.Folder ? 0 : 1, size = p.Size;
            // Only the link itself is deleted, never what it leads to.
            if (p.Folder && !p.Link)
            {
                FileTree t;
                try { t = WalkScanner.Scan(paths[i], null, stop, paths.Count > 16 ? 2 : 12); }
                catch (DirectoryNotFoundException) { all.Unknown.Add(i); continue; }
                all.Unreadable += t.UnreadableFolders;
                var prints = new ulong[t.Count];
                ulong sum = 0;
                for (int n = 1; n < t.Count; n++)
                {
                    ulong x = prints[t.Parent[n]];
                    foreach (char c in t.NameSpan(n)) x = Mix(x, c);
                    prints[n] = x = Mix(x, (long)(t.Flags[n] & (NodeFlags.Folder | NodeFlags.Link)));
                    // The walk finds things in no fixed order, so add rather than chain.
                    sum += t.IsFolder(n) ? Mix(x, 1) : Mix(Mix(x, t.Size[n]), t.Modified[n]);
                    if (t.IsFolder(n)) continue;
                    files++;
                    if (t.Is(n, NodeFlags.CloudOnly)) all.CloudOnly++;
                    if (t.Is(n, NodeFlags.HardLink)) continue;
                    size += t.Size[n];
                    all.Disk += t.Disk[n];
                }
                print = Mix(print, (long)sum);
            }
            else if (!p.Folder)
            {
                print = Mix(Mix(print, p.Size), p.Modified);
                if (p.CloudOnly) all.CloudOnly++;
                int left = p.Id != 0 && names.TryGetValue(p.Id, out int seen) ? seen : p.Names;
                if (left == p.Names) all.Disk += p.Disk;
                if (p.Id != 0) names[p.Id] = left - 1;
                else if (p.Names > 1) all.Shared = true;
            }
            all.Files += files;
            all.Items[i] = (p, files, size);
            all.Print = Mix(all.Print, (long)print);
        }
        all.Shared |= names.Values.Any(left => left > 0);
        return all;
    }

    static ulong Mix(ulong a, long b)
    {
        ulong x = (a ^ (ulong)b) * 0x9E3779B97F4A7C15;
        return (x ^ x >> 29) * 0xBF58476D1CE4E5B9 + 1;
    }
}
