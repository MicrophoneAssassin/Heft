using System.Globalization;
using System.IO.Enumeration;

namespace Heft.Core;

/// <summary>Search text such as: report *.pdf >100mb older:1y -draft</summary>
public sealed class Query
{
    readonly List<(string Text, bool Pattern, bool Exclude)> _names = [];
    readonly List<string> _exts = [];
    long _min = -1, _max = long.MaxValue, _after = long.MinValue, _before = long.MaxValue;
    long _notOver = long.MaxValue, _notUnder = long.MinValue, _notBefore = long.MinValue, _notAfter = long.MaxValue;

    public static Query Parse(string text)
    {
        var q = new Query();
        foreach (var (w, not) in Words(text))
        {
            if (w[0] == '>' && TrySize(w[1..], out long s)) { if (not) q._notOver = Math.Min(q._notOver, s); else q._min = s; }
            else if (w[0] == '<' && TrySize(w[1..], out s)) { if (not) q._notUnder = Math.Max(q._notUnder, s); else q._max = s; }
            else if (w.StartsWith("older:", StringComparison.OrdinalIgnoreCase) && TryAge(w[6..], out long t)) { if (not) q._notBefore = Math.Max(q._notBefore, t); else q._before = t; }
            else if (w.StartsWith("newer:", StringComparison.OrdinalIgnoreCase) && TryAge(w[6..], out t)) { if (not) q._notAfter = Math.Min(q._notAfter, t); else q._after = t; }
            else if (!not && w.StartsWith("*.") && w.Length > 2 && w.IndexOfAny(['*', '?', '.'], 2) < 0) q._exts.Add(w[2..]);
            else q._names.Add((w, w.AsSpan().ContainsAny('*', '?'), not));
        }
        return q;
    }

    /// <summary>Splits on spaces outside quotes. A minus in front leaves out the word or quoted phrase after it.</summary>
    static IEnumerable<(string Text, bool Not)> Words(string text)
    {
        for (int i = 0; i < text.Length;)
        {
            if (text[i] == ' ') { i++; continue; }
            bool not = text[i] == '-' && i + 1 < text.Length && text[i + 1] != ' ';
            if (not) i++;
            bool quoted = text[i] == '"';
            if (quoted) i++;
            int end = text.AsSpan(i).IndexOfAny(quoted ? "\"" : " \"");
            end = end < 0 ? text.Length : i + end;
            if (end > i) yield return (text[i..end], not);
            i = quoted ? end + 1 : end;
        }
    }

    public bool Matches(FileTree t, int n)
    {
        if (t.Disk[n] <= _min && t.Size[n] <= _min) return false;
        if (Math.Max(t.Disk[n], t.Size[n]) >= _max) return false;
        if (t.Modified[n] < _after || t.Modified[n] > _before) return false;
        long biggest = Math.Max(t.Disk[n], t.Size[n]);
        if (biggest > _notOver || biggest < _notUnder || t.Modified[n] <= _notBefore || t.Modified[n] >= _notAfter) return false;
        if (_exts.Count > 0 && !_exts.Contains(t.Extensions[t.Ext[n]], StringComparer.OrdinalIgnoreCase)) return false;
        foreach (var (text, pattern, exclude) in _names)
        {
            var name = t.NameSpan(n);
            bool hit = pattern ? FileSystemName.MatchesSimpleExpression(text, name) : name.Contains(text, StringComparison.OrdinalIgnoreCase);
            if (hit == exclude) return false;
        }
        return true;
    }

    public static bool TrySize(string s, out long bytes)
    {
        bytes = 0;
        s = s.Trim().ToLowerInvariant();
        if (s.EndsWith('b')) s = s[..^1];
        if (s.Length == 0) return false;
        int unit = "kmgt".IndexOf(s[^1]);
        if (unit >= 0) s = s[..^1];
        if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || !(v >= 0)) return false;
        bytes = (long)(v * Math.Pow(1024, unit + 1));
        return true;
    }

    static bool TryAge(string s, out long fileTime)
    {
        fileTime = 0;
        if (s.Length < 2 || !int.TryParse(s[..^1], out int v) || v is < 0 or > 5000) return false;
        var now = DateTime.UtcNow;
        DateTime? d = char.ToLowerInvariant(s[^1]) switch { 'd' => now.AddDays(-v), 'w' => now.AddDays(-7 * v), 'm' => now.AddMonths(-v), 'y' => now.AddYears(-Math.Min(v, 400)), _ => null };
        if (d is not { } when || when.Year < 1602) return false;
        fileTime = when.ToFileTimeUtc();
        return true;
    }
}
