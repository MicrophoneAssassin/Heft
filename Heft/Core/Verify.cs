using System.Text;

namespace Heft.Core;

/// <summary>Scans one drive both ways and reports where they disagree. Used to check the fast reader against Windows.</summary>
public static class Verify
{
    public static void Run(char drive, string reportPath)
    {
        var s = new StringBuilder();
        try
        {
            var a = NtfsScanner.ScanDrive(drive, null, default); a.Finish();
            var b = WalkScanner.Scan($@"{drive}:\", null, default); b.Finish();
            var info = new DriveInfo(drive.ToString());
            s.AppendLine($"file table: {a.Elapsed.TotalSeconds:0.00}s, {a.FileCount[0]:N0} files, size {a.Size[0]:N0}, disk {a.Disk[0]:N0}");
            s.AppendLine($"walk:       {b.Elapsed.TotalSeconds:0.00}s, {b.FileCount[0]:N0} files, size {b.Size[0]:N0}, disk {b.Disk[0]:N0}, unreadable {b.UnreadableFolders}");
            s.AppendLine($"drive used: {info.TotalSize - info.TotalFreeSpace:N0}");
            int same = 0, sizeDiff = 0, onlyTable = 0, onlyWalk = 0;
            var stack = new Stack<(int, int)>([(0, 0)]);
            void Note(ref int n, string kind, string path, string more = "") { if (n++ < 15) s.AppendLine($"  {kind}: {path} {more}"); }
            while (stack.TryPop(out var pair))
            {
                var theirs = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (int c in b.Children(pair.Item2)) theirs[b.Name(c)] = c;
                bool blind = b.Is(pair.Item2, NodeFlags.Unreadable);
                foreach (int c in a.Children(pair.Item1))
                {
                    if (a.Is(c, NodeFlags.System)) continue;
                    if (!theirs.Remove(a.Name(c), out int d)) { if (!blind) Note(ref onlyTable, "only in table", a.PathOf(c)); continue; }
                    if (a.IsFolder(c)) stack.Push((c, d));
                    else if (a.Size[c] != b.Size[d]) Note(ref sizeDiff, "size differs", a.PathOf(c), $"{a.Size[c]:N0} vs {b.Size[d]:N0}");
                    else same++;
                }
                foreach (int d in theirs.Values) Note(ref onlyWalk, "only in walk", b.PathOf(d));
            }
            s.AppendLine($"same {same:N0}, size differs {sizeDiff:N0}, only in table {onlyTable:N0}, only in walk {onlyWalk:N0}");
        }
        catch (Exception e) { s.AppendLine("FAILED " + e); }
        File.WriteAllText(reportPath, s.ToString());
    }
}
