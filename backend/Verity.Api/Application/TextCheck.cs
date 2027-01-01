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
    private const int MostAligned = 30; // columns: every one takes two numbers of the layout, and the database keeps 2,000 bytes of it
    private const int MostWidth = 2_000, MostTop = 10, Enough = 5; // full rows, before a table with other lines is believed. The worker learns from as many

    [GeneratedRegex(@"^[\s|+:=_*\u2500-\u257F-]*[-=_*\u2500\u2501\u2550]{3}[\s|+:=_*\u2500-\u257F-]*$")] private static partial Regex Drawn();
    [GeneratedRegex(@"^\s*[^:\s][^:]{0,60}:(\s|$)")] private static partial Regex Label();

    private readonly record struct Line(string Text, int Number, int Start, int End);
    private sealed record Way(int Width, int Records, int Uneven, int First, bool Names, string[] Header, object Format)
    {
        public int Columns { get; init; }
        public int Line { get; init; } // of the names, or of the first record
    }

    /// <returns>Every reading that could be the right one, or none. A person chooses if there are several.</returns>
    public static object[] Find(Stream file, Datasets.Definition dataset)
    {
        var ways = new List<Way>();
        var clear = false; // a separator runs through the file, so the blanks in it separate nothing, even if that reading can't be used
        foreach (var separator in new[] { ",", ";", "\t", "|", "^", "~", "\u2502", "\u2503", "\u2551" }) ways.AddRange(Separated(file, dataset, separator, ref clear));
        if (ways.Count == 0 && !clear && !Labels(file))
        {
            ways.AddRange(Separated(file, dataset, ":", ref clear).Where(w => w.Width > 2)); // two could be a label and its value
            (int[] Filled, List<Line> Tops, int Lines) seen = ([], [], 0);
            if (ways.Count == 0)
            {
                ways.AddRange(Aligned(file, dataset, 2, ref seen));
                ways.AddRange(Aligned(file, dataset, 1, ref seen));
            }
            var most = ways.Select(w => w.Columns).DefaultIfEmpty().Max();
            clear |= ways.Any(w => w.Uneven == 0 && w.Columns > 2); // every line is lined up, so single blanks are parts of names and values
            foreach (var separator in new[] { "  ", " " })
                if (!clear) ways.AddRange(Separated(file, dataset, separator, ref clear).Where(w => 5 * w.Uneven <= w.Records // any sentence has spaces
                    && !seen.Tops.Exists(l => (l.Number < w.Line && separator != " " || l.Number == w.Line && w.Names) && Mistaken(separator, l.Text, seen.Filled, seen.Lines))
                    && w.Columns >= most)); // where the columns are lined up, fewer of them means that two were taken for one
            ways = [.. ways.DistinctBy(w => (w.Columns, w.Names, string.Join('\n', w.Header)))];
        }
        if (ways.Any(w => w.First == 0)) ways.RemoveAll(w => w.First > 0); // lines above the table only if there is no reading without them
        return [.. ways.Where(w => !CsvCheck.Pairs(w.Header) && !Beside(w.Header) && CsvCheck.CheckNames(w.Names ? Numbered(w.Header) : Numbered(new string[w.Width]), dataset) is null).Select(w => w.Format)];
    }

    /// <summary>
    /// Whether blanks are misread in a file that is really lined up, by its line of names. Two blanks as the separator: "Age Sex" is two names if the blank
    /// between them runs through the file and there are values on both sides. One blank: "Client no   Age" has wide and narrow gaps, so a narrow one may be a part of a name.
    /// </summary>
    private static bool Mistaken(string separator, string names, int[] filled, int lines)
    {
        names = names.TrimEnd();
        var narrow = Enumerable.Range(1, Math.Max(names.Length - 2, 0)).Where(i => char.IsWhiteSpace(names[i]) && !char.IsWhiteSpace(names[i - 1]) && !char.IsWhiteSpace(names[i + 1])).ToArray();
        if (separator == " ") return narrow.Length > 0 && names.TrimStart().Contains("  ");
        return narrow.Any(i => 20 * filled[i] <= lines && Below(i - 1, -1) && Below(i + 1, 1));

        bool Below(int at, int step) // as far as two blanks, where the next name begins
        {
            for (; at >= 0 && at < names.Length && !(char.IsWhiteSpace(names[at]) && !narrow.Contains(at)); at += step) if (2 * filled[at] > lines) return true;
            return false;
        }
    }

    /// <summary>The same names twice in a row: each line holds two records, and only the first would be seen.</summary>
    private static bool Beside(string[] names) => names.Length >= 4 && names.Distinct().Count() > 1 && names[..(names.Length / 2)].SequenceEqual(names[((names.Length + 1) / 2)..]);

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

    private static IEnumerable<Way> Separated(Stream file, Datasets.Definition dataset, string separator, ref bool clear)
    {
        var (plain, escapes) = Separated(file, dataset, separator, false, ref clear);
        if (!escapes) return plain;
        var (escaped, _) = Separated(file, dataset, separator, true, ref clear);
        return escaped.Count > 0 && (plain.Count == 0 || escaped[0].Uneven < plain[0].Uneven) ? escaped : plain;
    }

    /// <summary>One pass. Each of the first records could be the line with the names: the right one is that which most later records agree with.</summary>
    private static (List<Way> Ways, bool Escapes) Separated(Stream file, Datasets.Definition dataset, string separator, bool escape, ref bool clear)
    {
        var (candidates, above, records, escapes) = (new List<Candidate>(), new List<(int Line, List<string>? Cells)>(), 0, false);
        using var reader = CsvCheck.Text(file);
        var lines = new Lines(reader);
        try
        {
            while (Next(lines, separator, escape, ref escapes) is var (cells, line, right) && cells is not null)
            {
                if (cells.Any(c => c.Contains('\0'))) return ([], false);
                foreach (var c in candidates) c.See(cells, right);
                if (records < MostTop) above.Add((line, right ? cells : null));
                if (records < MostTop && right)
                {
                    var named = cells.FindLastIndex(c => !string.IsNullOrWhiteSpace(c)) + 1;
                    foreach (var width in new[] { named, cells.Count }.Distinct().Where(w => w is >= 2 and <= CsvCheck.MaxColumns))
                        candidates.Add(new(records, line, width, [.. cells.Take(width).Select(c => c.Trim())]));
                }
                records++;
            }
        }
        catch (Exception e) when (e is DecoderFallbackException or InvalidDataException)
        {
            return ([], false);
        }
        if (candidates.MaxBy(c => c.Even) is not { } best) return ([], escapes);
        if (separator[0] == ' ' && best.Cells.Where(c => c.Length > 0 && !c.Any(char.IsLetterOrDigit)).GroupBy(c => c).Any(g => g.Count() > 1)) return ([], escapes); // "->" between the values is no column
        clear |= best.Width > 2 && 2 * best.Even >= records - best.Index - 1 && best.Even > 1;
        // Lines above a record: one that could hold the names doesn't fit the rows then, and nobody knows which name is missing. A title or a torn record is none, and stays as a row that is set aside.
        if (best.Index > 0 && (best.Repeats || best.Cells.Any(CsvCheck.LooksLikeData))
            && above.Take(best.Index).Any(a => a.Cells is null || 2 * a.Cells.Count >= best.Width && !a.Cells.Any(CsvCheck.LooksLikeData))) return ([], escapes);
        return ([.. Named(best.Cells, dataset, best.Repeats).Select(names =>
        {
            var rows = names ? records - best.Index - 1 : records;
            var filled = names ? best.Filled : [.. best.Filled.Select((f, i) => f || best.Cells[i].Length > 0)];
            var columns = filled.Where((f, i) => f || names && best.Cells[i].Length > 0).Count();
            var uneven = rows - best.Even - (names ? 0 : 1);
            object format = escape ? new { kind = "delimited", separator, records = rows, columns, width = best.Width, line = names ? best.Line : above[0].Line, names, uneven, escape }
                : new { kind = "delimited", separator, records = rows, columns, width = best.Width, line = names ? best.Line : above[0].Line, names, uneven };
            return new Way(best.Width, rows, uneven, best.Index, names, best.Cells, format) { Columns = columns, Line = best.Line };
        }).Where(w => w.Records > 0 && 2 * w.Uneven <= w.Records && w.Records > w.Uneven && w.Columns > 1 && (w.Uneven == 0 || best.Even >= Enough))], escapes);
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

    /// <summary>
    /// Where nearly every line and the names have a blank, one column ends and the next begins. Each of the first lines could be the one with the names:
    /// the right one is that which shows the most columns. If that is a line with values, the names don't fit the rows, and this reading is no good.
    /// </summary>
    private static List<Way> Aligned(Stream file, Datasets.Definition dataset, int gap, ref (int[] Filled, List<Line> Tops, int Lines) seen)
    {
        var (all, tops, lines) = (new int[MostWidth], new List<Line>(), 0);
        using (var reader = CsvCheck.Text(file))
            try
            {
                for (var from = new Lines(reader); from.Peek(0) is { } line; from.Drop(1))
                {
                    if (string.IsNullOrWhiteSpace(line.Text) || Drawn().IsMatch(line.Text)) continue;
                    if (line.Text.Length > MostWidth || line.Text.Any(c => c is '\t' or '\0' || char.IsSurrogate(c))) return [];
                    for (var i = 0; i < line.Text.Length; i++) if (!char.IsWhiteSpace(line.Text[i])) all[i]++;
                    if (tops.Count < 2 * MostTop) tops.Add(line);
                    lines++;
                }
            }
            catch (Exception e) when (e is DecoderFallbackException or InvalidDataException)
            {
                return [];
            }
        seen = ([.. all], tops, lines);
        // Mostly the rows hold a number or a date and the names don't. Then the names are the last line before the rows, and a title above them can't be taken for them.
        var data = tops.ConvertAll(l => l.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Any(CsvCheck.LooksLikeData));
        var start = Math.Max(Enumerable.Range(0, data.Count).FirstOrDefault(i => data[i] && data.ElementAtOrDefault(i + 1), data.IndexOf(true)), 0); // a title can hold a date too
        var sure = data.Skip(start).Count(d => d) is var n && n > 1 && 5 * n >= 4 * (data.Count - start);
        (int Line, List<(int Start, int End)> Runs, string[] Cells, int[] Filled) best = (0, [], [], []);
        for (var k = 0; k < Math.Min(MostTop, tops.Count) && lines - k > 3; k++)
        {
            for (var i = 0; i < tops[k].Text.Length; i++) if (!char.IsWhiteSpace(tops[k].Text[i])) all[i]--;
            foreach (var most in new[] { 0, (lines - k) / 10 })
                if ((!sure || k == Math.Max(start - 1, 0)) && (Runs(tops[k].Text, all, most, gap, Strip.Sure) ?? Runs(tops[k].Text, all, most, gap)) is { } runs && runs.Count > best.Runs.Count)
                    best = (k, runs, Cells(tops[k].Text, runs), [.. all]);
        }
        var ways = Lined(best);
        // One blank below one another in every line, and nothing that says whether two columns meet there: both readings, and a person chooses.
        if (gap == 2 && ways.Count > 0)
            ways.AddRange(new[] { 0, (lines - best.Line) / 10 }.Select(most => Runs(tops[best.Line].Text, best.Filled, most, gap, Strip.Any)).Where(r => r?.Count > best.Runs.Count)
                .Select(r => Lined((best.Line, r!, Cells(tops[best.Line].Text, r!), best.Filled))).FirstOrDefault(w => w.Count > 0) ?? []);
        return ways;

        List<Way> Lined((int Line, List<(int Start, int End)> Runs, string[] Cells, int[] Filled) way)
        {
            var (index, columns, cells, filled) = way;
            if (columns.Count is < 2 or > MostAligned || cells.Any(c => c.Contains(gap == 1 ? " " : "  "))) return []; // with one blank between columns, nobody can tell a name of two words from two names
            var records = lines - index - 1;
            var values = tops.Skip(index + 1).Select(l => (l.Text, Cells: Cells(l.Text, columns))).ToArray();
            if (values.Count(v => v.Cells.Any(c => c.Contains("  "))) > 1 || columns.Any(r => !Enumerable.Range(r.Start, r.End - r.Start).Any(i => 10 * filled[i] > records))) return []; // two columns under one name, or a name above nothing
            var repeats = values.Any(v => v.Cells.Zip(cells).Any(c => c.First.Length > 0 && c.First.Equals(c.Second, StringComparison.OrdinalIgnoreCase)) && v.Text.Trim() != tops[index].Text.Trim());
            if (index > 0 && (repeats || cells.Any(CsvCheck.LooksLikeData))) return [];
            if (columns.Any(r => Enumerable.Range(r.Start, r.End - r.Start).Where(i => 10 * filled[i] > records).ToArray() is var at && at.Zip(at.Skip(1), (a, b) => b - a > 2).Any(x => x))) return [];
            columns[0] = (0, columns[0].End);
            var uneven = columns.Zip(columns.Skip(1), (a, b) => Enumerable.Range(a.End, b.Start - a.End).Max(i => filled[i])).Max(); // the least number of lines that reach into a gap
            return [.. Named(cells, dataset, repeats).Select(names => new Way(columns.Count, records + (names ? 0 : 1), uneven, index, names, cells, new
            {
                kind = "aligned", starts = columns.ConvertAll(r => r.Start), ends = columns.ConvertAll(r => r.End), records = records + (names ? 0 : 1), columns = columns.Count, width = columns.Count, line = tops[index].Number, names, uneven,
            }) { Columns = columns.Count })];
        }
    }

    private static string[] Cells(string line, List<(int Start, int End)> runs) => [.. runs.Select(r => line[Math.Min(r.Start, line.Length)..Math.Min(r.End, line.Length)].Trim())];

    private enum Strip { None, Sure, Any }

    /// <summary>The columns, if every one of them has something in the line with the names. "most" lines may have something in a gap.</summary>
    private static List<(int Start, int End)>? Runs(string names, int[] filled, int most, int gap, Strip strip = Strip.None)
    {
        List<(int Start, int End)> runs = [];
        for (var i = 0; i < MostWidth; i++)
            if (filled[i] > most || i < names.Length && !char.IsWhiteSpace(names[i]))
            {
                if (runs.Count > 0 && Blank(runs[^1].End, i) < gap && !Border(runs[^1], i)) runs[^1] = (runs[^1].Start, i + 1);
                else runs.Add((i, i + 1));
            }
        for (var k = runs.Count - 1; gap == 2 && k >= 0; k--) // a word of a name with nothing below it, such as "no" in "Client no", belongs to the word beside it
        {
            var (start, end) = runs[k];
            if (filled[start..end].Any(f => f > most)) continue;
            var (left, right) = (k > 0 && start > 1 && !char.IsWhiteSpace(names[start - 2]), k + 1 < runs.Count && end + 1 < names.Length && !char.IsWhiteSpace(names[end + 1]));
            if (left && right) right = filled[runs[k - 1].End - 1] > most || filled[runs[k + 1].Start] <= most; // the one before, if its first word is wider than the values already
            if (left == right) continue;
            runs[left ? k - 1 : k] = left ? (runs[k - 1].Start, end) : (start, runs[k + 1].End);
            runs.RemoveAt(left ? k : k + 1);
        }
        return Cells(names, runs).Contains("") ? null : runs;

        // One blank in every line. Two columns meet there for sure if the names are further apart, or if the values before it have different lengths and all
        // end there (numbers at the right) or are filled up with blanks until there (words at the left). In "Ruth Novak" and "Bo Silva" the shorter word pulls
        // the next one into the gap, so then it is one column.
        bool Border((int Start, int End) before, int at)
        {
            if (strip == Strip.None || gap != 2 || at <= before.End || at >= names.Length || string.IsNullOrWhiteSpace(names[before.Start..before.End])) return false;
            bool Full(int i) => filled[i] > most && 5 * filled[i] >= 4 * filled.Max();
            var (first, last) = (filled[before.Start], filled[before.End - 1]);
            var next = at;
            while (next < names.Length && char.IsWhiteSpace(names[next]) && filled[next] > most) next++;
            return strip == Strip.Any || char.IsWhiteSpace(names[before.End - 1]) || next > at && next < names.Length && !char.IsWhiteSpace(names[next])
                || Math.Abs(first - last) > 2 * filled[before.End] && (first < last && Full(before.End - 1) || last < first && Full(before.Start) && Full(at));
        }

        // How wide the blank is below the names, where even the names have one. A name can reach further than the values below it.
        int Blank(int from, int to)
        {
            if (from >= to) return 0;
            while (from > 0 && filled[from - 1] <= most) from--;
            while (to < MostWidth && filled[to] <= most) to++;
            return to - from;
        }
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
        private readonly StringBuilder _text = new();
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
            var (text, start) = (_text.Clear(), _at);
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
