using System.Text;
using System.Text.RegularExpressions;
using Verity.Api.Domain;

namespace Verity.Api.Application;

/// <summary>
/// Finds the table in a text file of which no simple reading fits every line: rows with another number of values, lines above the names, no
/// names at all, columns that are only lined up with spaces. It says how the file is laid out and how many records it has, and reads no value.
/// The worker (uneven.py) puts the values into columns, and stops if it doesn't count the same records and columns.
/// </summary>
public static partial class TextCheck
{
    private const int MostLines = 20, MostText = 20_000; // of one value over several lines, as in uneven.py
    private const int MostWidth = 2_000, MostTop = 10;

    [GeneratedRegex(@"^[\s|+:=_*-]*[-=_*]{3}[\s|+:=_*-]*$")] private static partial Regex Drawn();
    [GeneratedRegex(@"^\s*[^:\d\s][^:\d]{0,40}:(\s|$)")] private static partial Regex Label();

    private readonly record struct Line(string Text, int Number, int Start, int End);
    private sealed record Way(int Width, int Records, int Uneven, int First, bool Names, string[] Header, object Format)
    {
        public int Columns { get; init; }
    }

    /// <returns>Every reading that could be the right one, or none. A person chooses if there are several.</returns>
    public static object[] Find(Stream file, Datasets.Definition dataset)
    {
        var ways = new List<Way>();
        foreach (var separator in new[] { ",", ";", "\t", "|" }) ways.AddRange(Separated(file, dataset, separator));
        if (ways.Count == 0 && !Labels(file))
        {
            foreach (var gap in new[] { 2, 1 }) ways.AddRange(Aligned(file, dataset, gap));
            foreach (var separator in new[] { "  ", " " }) ways.AddRange(Separated(file, dataset, separator).Where(w => 5 * w.Uneven <= w.Records)); // any sentence has spaces
            ways = [.. ways.DistinctBy(w => (w.Columns, w.Names))];
        }
        if (ways.Any(w => w.First == 0)) ways.RemoveAll(w => w.First > 0); // lines above the table only if there is no reading without them
        return [.. ways.Where(w => CsvCheck.CheckNames(w.Names ? Numbered(w.Header) : Numbered(new string[w.Width]), dataset) is null).Select(w => w.Format)];
    }

    /// <summary>As in uneven.py: a name that comes twice says which one it is, and a column without a name says where it stands.</summary>
    private static string[] Numbered(string[] names)
    {
        var seen = new Dictionary<string, int>();
        return [.. names.Select((n, i) => string.IsNullOrEmpty(n) ? $"Column {i + 1}" : names.Count(x => x == n) == 1 ? n : $"{n} ({seen[n] = seen.GetValueOrDefault(n) + 1})")];
    }

    // ---------- Values between separators ----------

    private sealed class Candidate(int index, int line, int width, string[] cells)
    {
        public readonly int Index = index, Line = line, Width = width;
        public readonly string[] Cells = cells;
        public readonly bool[] Filled = new bool[width];
        public int Even;
        public bool Repeats; // one of its cells comes back as a value further down, so it may be a row like the others. The whole line once more is only the names on a new page

        public bool Fits(List<string> cells) => cells.Count == Width || cells.Count > Width && cells.Skip(Width).All(string.IsNullOrWhiteSpace);
        public void See(List<string> cells, bool right)
        {
            if (!right || !Fits(cells)) return;
            Even++;
            for (var i = 0; i < Width; i++) Filled[i] |= !string.IsNullOrWhiteSpace(cells[i]);
            var same = Cells.Where((c, i) => c.Length > 0 && c.Equals(cells[i].Trim(), StringComparison.OrdinalIgnoreCase)).Count();
            Repeats |= same > 0 && same < Cells.Count(c => c.Length > 0);
        }
    }

    private static IEnumerable<Way> Separated(Stream file, Datasets.Definition dataset, string separator)
    {
        var (plain, escapes) = Separated(file, dataset, separator, false);
        if (!escapes) return plain;
        var (escaped, _) = Separated(file, dataset, separator, true);
        return escaped.Count > 0 && (plain.Count == 0 || escaped[0].Uneven < plain[0].Uneven) ? escaped : plain;
    }

    /// <summary>One pass. Each of the first records could be the line with the names: the right one is that which most later records agree with.</summary>
    private static (List<Way> Ways, bool Escapes) Separated(Stream file, Datasets.Definition dataset, string separator, bool escape)
    {
        var (candidates, widths, records, escapes) = (new List<Candidate>(), new List<int>(), 0, false);
        using var reader = CsvCheck.Text(file);
        var lines = new Lines(reader);
        try
        {
            while (Next(lines, separator, escape, ref escapes) is var (cells, line, right) && cells is not null)
            {
                if (cells.Any(c => c.Contains('\0'))) return ([], false);
                foreach (var c in candidates) c.See(cells, right);
                if (records < MostTop && right)
                {
                    var named = cells.FindLastIndex(c => !string.IsNullOrWhiteSpace(c)) + 1;
                    foreach (var width in new[] { named, cells.Count }.Distinct().Where(w => w is >= 2 and <= CsvCheck.MaxColumns))
                        candidates.Add(new(records, line, width, [.. cells.Take(width).Select(c => c.Trim())]));
                    widths.Add(named);
                }
                else if (records < MostTop) widths.Add(cells.Count);
                records++;
            }
        }
        catch (Exception e) when (e is DecoderFallbackException or InvalidDataException)
        {
            return ([], false);
        }
        if (candidates.MaxBy(c => c.Even) is not { } best) return ([], escapes);
        // Lines with several values above it: then it is the line with the names only if nothing in it looks like a value. Otherwise the names don't fit the rows, and nobody knows which name is missing.
        if (widths.Take(best.Index).Any(w => w > 1) && (best.Repeats || best.Cells.Any(CsvCheck.LooksLikeData))) return ([], escapes);
        return ([.. Named(best.Cells, dataset, best.Repeats).Select(names =>
        {
            var rows = records - best.Index - (names ? 1 : 0);
            var filled = names ? best.Filled : [.. best.Filled.Select((f, i) => f || best.Cells[i].Length > 0)];
            var columns = filled.Where((f, i) => f || names && best.Cells[i].Length > 0).Count();
            var uneven = rows - best.Even - (names ? 0 : 1);
            object format = escape ? new { kind = "delimited", separator, records = rows, columns, width = best.Width, line = best.Line, names, uneven, escape }
                : new { kind = "delimited", separator, records = rows, columns, width = best.Width, line = best.Line, names, uneven };
            return new Way(best.Width, rows, uneven, best.Index, names, best.Cells, format) { Columns = columns };
        }).Where(w => w.Records > 0 && 2 * w.Uneven <= w.Records && w.Records > w.Uneven && w.Columns > 1)], escapes);
    }

    /// <summary>Whether the line holds the names of the columns. Both, when some of its values look like data and most don't: then a person decides.</summary>
    private static bool[] Named(string[] cells, Datasets.Definition dataset, bool repeats = false)
    {
        var data = cells.Count(CsvCheck.LooksLikeData);
        return data == 0 && !repeats || !dataset.Columns.Except(cells).Any() ? [true] : 2 * data >= cells.Count(c => c.Length > 0) ? [false] : [true, false];
    }

    /// <summary>The next record. One that isn't right costs its first line only: the next line starts a new one.</summary>
    private static (List<string>? Cells, int Line, bool Right) Next(Lines lines, string separator, bool escape, ref bool escapes)
    {
        while (lines.Peek(0) is { } line)
        {
            lines.Drop(1);
            if (string.IsNullOrWhiteSpace(line.Text) || Drawn().IsMatch(line.Text)) continue;
            escapes |= line.Text.Contains('\\');
            var text = separator[0] == ' ' ? line.Text.Trim() : line.Text;
            var start = separator[0] == ' ' ? line.Start + line.Text.Length - line.Text.TrimStart().Length : line.Start;
            var (cells, right, open) = Split(text, separator, escape);
            var (joined, more, says) = (default(StringBuilder), 0, 0);
            for (; open && lines.Peek(more) is { } next; more++)
            {
                (joined ??= new(text)).Append('\n');
                if (!string.IsNullOrWhiteSpace(next.Text) && !Drawn().IsMatch(next.Text))
                {
                    if (next.Number - line.Number >= MostLines || next.End - start > MostText) break;
                    says = more + 1;
                }
                joined.Append(next.Text);
                if (next.Text.Contains('"')) (cells, right, open) = Split(joined.ToString(), separator, escape);
            }
            if (right) lines.Drop(says);
            else cells = Split(text, separator, escape, literal: true).Cells;
            return (cells, line.Number, right);
        }
        return (null, 0, false);
    }

    private static (List<string> Cells, bool Right, bool Open) Split(string text, string separator, bool escape, bool literal = false)
    {
        // How long the separator is that begins here, or 0. Two blanks or a tab, any run of blanks, or one character.
        int Between(int at)
        {
            if (separator[0] != ' ') return text[at] == separator[0] ? 1 : 0;
            var end = at;
            while (end < text.Length && text[end] is ' ' or '\t') end++;
            return end - at >= separator.Length ? end - at : separator.Length == 2 && text[at] == '\t' ? 1 : 0;
        }
        var cells = new List<string>();
        for (var at = 0; ; at += Between(at))
        {
            var from = at;
            while (at < text.Length && text[at] is ' ' or '\t' && Between(at) == 0) at++;
            if (!literal && at < text.Length && text[at] == '"')
            {
                var begin = ++at;
                for (; at < text.Length; at++)
                    if (escape && text[at] == '\\') at++;
                    else if (text[at] == '"' && at + 1 < text.Length && text[at + 1] == '"') at++;
                    else if (text[at] == '"') break;
                if (at >= text.Length) return (cells, false, true);
                cells.Add(text[begin..at++]);
                while (at < text.Length && text[at] is ' ' or '\t' && Between(at) == 0) at++;
                if (at < text.Length && Between(at) == 0) return (cells, false, false);
            }
            else
            {
                for (at = from; at < text.Length && Between(at) == 0; at++)
                    if (escape && text[at] == '\\' && at + 1 < text.Length) at++;
                cells.Add(text[from..Math.Min(at, text.Length)]);
            }
            if (at >= text.Length) return (cells, true, false);
        }
    }

    // ---------- Columns that are lined up ----------

    /// <summary>Where nearly every line and the names have a blank, one column ends and the next begins. Each column needs its name above it.</summary>
    private static List<Way> Aligned(Stream file, Datasets.Definition dataset, int gap)
    {
        foreach (var top in new[] { false, true })
        {
            var (filled, first, number, records) = (new int[MostWidth], default(Line), 0, 0);
            var lines = new List<Line>();
            using (var reader = CsvCheck.Text(file))
            {
                var all = new Lines(reader);
                try
                {
                    for (; all.Peek(0) is { } line; all.Drop(1))
                    {
                        if (string.IsNullOrWhiteSpace(line.Text) && top && number == 0 && line.Number <= MostTop && line.Number > 1) number = line.Number; // the table begins below the first empty line
                        if (string.IsNullOrWhiteSpace(line.Text) || Drawn().IsMatch(line.Text) || top && number == 0) continue;
                        if (line.Text.Length > MostWidth || line.Text.Any(c => c is '\t' or '\0' || char.IsSurrogate(c))) return [];
                        if (first.Text is null) first = line;
                        else
                        {
                            records++;
                            for (var i = 0; i < line.Text.Length; i++) if (!char.IsWhiteSpace(line.Text[i])) filled[i]++;
                        }
                    }
                }
                catch (Exception e) when (e is DecoderFallbackException or InvalidDataException)
                {
                    return [];
                }
            }
            if (records < 3) continue;
            foreach (var most in new[] { 0, records / 10 })
            {
                var says = (int i) => i < first.Text.Length && !char.IsWhiteSpace(first.Text[i]);
                List<(int Start, int End)> runs = [];
                for (var i = 0; i < MostWidth; i++)
                    if (filled[i] > most || says(i))
                    {
                        if (runs.Count > 0 && Blank(runs[^1].End, i) < gap) runs[^1] = (runs[^1].Start, i + 1);
                        else runs.Add((i, i + 1));
                    }
                // How wide the blank is below the names, where even the names have one. A name can reach further than the values below it.
                int Blank(int from, int to)
                {
                    if (from >= to) return 0;
                    while (from > 0 && filled[from - 1] <= most) from--;
                    while (to < MostWidth && filled[to] <= most) to++;
                    return to - from;
                }
                var cells = runs.Select(r => first.Text[Math.Min(r.Start, first.Text.Length)..Math.Min(r.End, first.Text.Length)].Trim()).ToArray();
                if (runs.Count is < 2 or > CsvCheck.MaxColumns || cells.Contains("")) continue;
                if (runs.Any(Holds2)) return []; // the lines show two columns under what looks like one name
                runs[0] = (0, runs[0].End);
                bool Holds2((int Start, int End) run)
                {
                    var values = Enumerable.Range(run.Start, run.End - run.Start).Where(i => filled[i] > most).ToArray();
                    return values.Zip(values.Skip(1), (a, b) => b - a > 2).Any(x => x);
                }
                var uneven = runs.Zip(runs.Skip(1), (a, b) => Enumerable.Range(a.End, b.Start - a.End).Max(i => filled[i])).DefaultIfEmpty(0).Max(); // the least number of lines that reach into a gap
                return [.. Named(cells, dataset).Select(names => new Way(runs.Count, records + (names ? 0 : 1), uneven, top ? 1 : 0, names, cells, new
                {
                    kind = "aligned", starts = runs.ConvertAll(r => r.Start), ends = runs.ConvertAll(r => r.End), records = records + (names ? 0 : 1), columns = runs.Count, width = runs.Count, line = first.Number, names, uneven,
                }) { Columns = runs.Count })];
            }
        }
        return [];
    }

    /// <summary>Most lines are "Label: value". Then the spaces in them separate nothing.</summary>
    private static bool Labels(Stream file)
    {
        using var reader = CsvCheck.Text(file);
        var (labels, all) = (0, 0);
        try
        {
            for (var lines = new Lines(reader); lines.Peek(0) is { } line; lines.Drop(1))
                if (!string.IsNullOrWhiteSpace(line.Text)) (labels, all) = (labels + (Label().IsMatch(line.Text) ? 1 : 0), all + 1);
        }
        catch (Exception e) when (e is DecoderFallbackException or InvalidDataException)
        {
            return true;
        }
        return 2 * labels >= all;
    }

    // ---------- Lines ----------

    /// <summary>Lines with their places. A few can be looked at in advance, so a 50 MB file never fills the memory.</summary>
    private sealed class Lines(TextReader reader)
    {
        private readonly List<Line> _ahead = [];
        private int _number, _at;

        public Line? Peek(int n)
        {
            while (_ahead.Count <= n)
                if (Read() is { } line) _ahead.Add(line); else return null;
            return _ahead[n];
        }

        public void Drop(int n) => _ahead.RemoveRange(0, n);

        private Line? Read()
        {
            if (reader.Peek() < 0) return null;
            var (text, start) = (new StringBuilder(), _at);
            for (int c; (c = reader.Read()) >= 0;)
            {
                _at++;
                if (c is '\n' or '\r')
                {
                    if (c == '\r' && reader.Peek() == '\n') _at += Math.Sign(reader.Read());
                    return new(text.ToString(), ++_number, start, start + text.Length);
                }
                if (text.Append((char)c).Length > CsvCheck.MostRow) throw new InvalidDataException(); // no table has such a line
            }
            return new(text.ToString(), ++_number, start, _at);
        }
    }
}
