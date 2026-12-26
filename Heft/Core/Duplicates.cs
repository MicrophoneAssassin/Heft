using System.Security.Cryptography;

namespace Heft.Core;

/// <summary>Finds files whose contents are identical, not just their names or sizes.</summary>
public static class Duplicates
{
    public sealed record Group(long Size, int[] Files);

    const int Sample = 64 << 10;

    public static List<Group> Find(FileTree t, int scope, long minSize, Action<long, long> progress, CancellationToken stop)
    {
        var under = t.Under(scope);
        // Reading a cloud-only file would download it, and extra names for one file aren't copies.
        const NodeFlags skip = NodeFlags.Folder | NodeFlags.HardLink | NodeFlags.System | NodeFlags.CloudOnly | NodeFlags.Deleted | NodeFlags.Link;
        var bySize = Enumerable.Range(0, t.Count)
            .Where(i => under[i] && (t.Flags[i] & skip) == 0 && t.Size[i] >= minSize)
            .GroupBy(i => t.Size[i]).Where(g => g.Count() > 1).ToList();

        // Cheap check first: the start and end of each file rule out most pairs.
        var candidates = Refine(t, bySize.Select(g => g.ToArray()), whole: false, _ => { }, stop);
        long total = candidates.Sum(g => g.Sum(i => t.Size[i])), done = 0;
        progress(0, total);
        var same = Refine(t, candidates, whole: true, n => progress(Interlocked.Add(ref done, n), total), stop);
        return same.Select(g => new Group(t.Size[g[0]], g)).OrderByDescending(g => g.Size * (g.Files.Length - 1)).ToList();
    }

    static List<int[]> Refine(FileTree t, IEnumerable<int[]> groups, bool whole, Action<long> read, CancellationToken stop)
    {
        var jobs = groups.SelectMany((g, i) => g.Select(n => (Group: i, Node: n))).ToArray();
        var keys = new string?[jobs.Length];
        Parallel.For(0, jobs.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6), CancellationToken = stop }, i =>
            keys[i] = Hash(t.PathOf(jobs[i].Node), t.Size[jobs[i].Node], whole, read, stop));
        return jobs.Select((j, i) => (j, Key: keys[i])).Where(x => x.Key != null)
            .GroupBy(x => (x.j.Group, x.Key)).Where(g => g.Count() > 1).Select(g => g.Select(x => x.j.Node).ToArray()).ToList();
    }

    static string? Hash(string path, long expected, bool whole, Action<long> read, CancellationToken stop)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            if (f.Length != expected) return null; // changed since the scan
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[whole ? 1 << 20 : Sample];
            int n;
            if (!whole)
            {
                sha.AppendData(buffer, 0, f.ReadAtLeast(buffer, buffer.Length, false));
                f.Seek(Math.Max(0, expected - Sample), SeekOrigin.Begin);
                sha.AppendData(buffer, 0, f.ReadAtLeast(buffer, buffer.Length, false));
            }
            else
                while ((n = f.Read(buffer)) > 0) { stop.ThrowIfCancellationRequested(); sha.AppendData(buffer, 0, n); read(n); }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
