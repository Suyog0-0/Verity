using System.Text;
using System.Text.RegularExpressions;
using Verity.Api.Domain;

namespace Verity.Api.Application;

/// <summary>
/// Checks the encoding, header and shape of a CSV, or of text with another separator. It never judges the values (that is Phase 4) and never changes the
/// file. Messages don't quote the file: in a CSV without a header, the first line is somebody's record.
/// Columns may have other names than Verity's: which one is which is asked during the preparation, never guessed here.
/// </summary>
public static partial class CsvCheck
{
    public sealed record Problem(string Code, string Reason);

    public const int MaxColumns = 60;
    public const int MostRow = 100_000; // characters
    private const int MaxNameBytes = 100;

    /// <param name="Records">How many there are, when nothing is wrong.</param>
    /// <param name="Exact">The columns are exactly Verity's own.</param>
    public sealed record Reading(Problem? Problem, int Columns, int Records, bool Exact);

    /// <summary>The file as text, from its start: UTF-8, or UTF-16 if it begins with the mark of that.</summary>
    public static StreamReader Text(Stream file)
    {
        Encoding encoding = Utf16(file) is { } big ? new UnicodeEncoding(big, byteOrderMark: true, throwOnInvalidBytes: true) : new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);
        return new(file, encoding, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
    }

    /// <returns>Whether its first byte is the high one, or null for any other text.</returns>
    public static bool? Utf16(Stream file)
    {
        Span<byte> first = stackalloc byte[2];
        file.Position = 0;
        first = first[..file.ReadAtLeast(first, 2, throwOnEndOfStream: false)];
        file.Position = 0;
        return first switch { [0xFF, 0xFE] => false, [0xFE, 0xFF] => true, _ => null };
    }

    public static Reading Run(Stream csv, Datasets.Definition dataset, char separator = ',')
    {
        var columns = 0;
        var problem = Check(csv, dataset, separator, ref columns, out var records, out var exact);
        return new(problem, columns, records, exact);
    }

    private static Problem? Check(Stream csv, Datasets.Definition dataset, char separator, ref int columns, out int records, out bool exact)
    {
        (records, exact) = (0, false);
        using var reader = Text(csv);
        try
        {
            var parser = new CsvReader(reader, separator);
            if (parser.ReadRow() is not { } header)
                return new("empty_file", "The file is empty.");
            // A spreadsheet often writes separators after the last column. Without a name and without a value there, nothing is lost.
            var written = header.Length;
            header = header[..(Array.FindLastIndex(header, h => !string.IsNullOrWhiteSpace(h)) + 1)];
            columns = header.Length;
            if (columns == 1 && separator != ',') return null; // this separator isn't used in the file
            if (header.Any(h => Data().IsMatch(h.Trim())) && dataset.Columns.Except(header.Select(h => h.Trim())).Any())
                return new("no_header", "The first line looks like a record, not like the names of the columns. Add a line with the names.");
            if (CheckNames(header, dataset) is { } problem)
                return problem;

            var (rows, uneven, padded, wide) = (0, new List<(int Row, int Values)>(), written > columns, columns);
            var (named, known, repeats, again) = (header.Count(h => h.Trim().Length > 0), !dataset.Columns.Except(header.Select(h => h.Trim())).Any(), false, false);
            while (parser.ReadRow() is { } fields)
            {
                rows++;
                if (fields.Any(f => f.Contains('\0')))
                    return new("invalid_csv", "The file contains binary data, so it isn't a CSV text file.");
                if (wide > 2 && fields.Any(f => f.AsSpan().ContainsAny('\n', '\r') && f.Split('\n', '\r').Any(line => line.Count(c => c == separator) >= wide - 1)))
                    return new("invalid_csv", $"One value in data row {rows} holds whole rows. Check the file for a quotation mark that doesn't belong there.");
                // A name that comes back as a value of its own column may be a value itself. All of them at once are the names on a new page. That line and a total are no records.
                var same = header.Zip(fields).Count(p => p.First.Trim().Length > 0 && p.First.Trim().Equals(p.Second.Trim(), StringComparison.OrdinalIgnoreCase));
                if (same == named || Total().IsMatch(string.Join(separator, fields)) && fields.Any(string.IsNullOrWhiteSpace)) again = true; else if (same > 0 && !known) repeats = true;
                if (fields.Length == columns) continue;
                if (fields.Length > columns && fields[columns..].All(string.IsNullOrWhiteSpace)) padded = true;
                else if (fields.Length > columns && written > columns) return new("unnamed_column", $"Column {columns + 1} has no name, but data row {rows} has a value there.");
                else uneven.Add((rows, fields.Length));
            }
            // Which value belongs to which column can't be known then, so none of these rows is read by guessing. All are named at once.
            if (uneven is [var one])
                return new("invalid_csv", $"Data row {one.Row} has {one.Values} values, but the header has {columns} columns.{Quote(separator)}");
            if (uneven.Count > 1)
                return new("invalid_csv", $"{uneven.Count} data rows don't have {columns} values, as the header has: {string.Join(", ", uneven.Take(5).Select(u => $"row {u.Row} has {u.Values}"))}{(uneven.Count > 5 ? $", and {uneven.Count - 5} more" : "")}.{Quote(separator)}");
            if (rows == 0) return new("empty_file", "The file has a header but no data rows.");
            if (repeats) return new("no_header", "The first line may be a record, because some of its values come again below it. Add a line with the names.");
            if (again) return new("not_a_record", "The names of the columns or a total stand between the records.");
            (records, exact) = (rows, !padded && columns == dataset.Columns.Length && !dataset.Columns.Except(header).Any());
            return null;
        }
        catch (CsvReader.RowTooLongException)
        {
            return new("invalid_csv", "A row is longer than 100 lines or 100,000 characters. Check the file for a quotation mark that is never closed.");
        }
        catch (CsvReader.MalformedException e)
        {
            return new("invalid_csv", $"Line {e.Line} isn't valid CSV. Check its quotation marks.");
        }
        catch (DecoderFallbackException)
        {
            return new("invalid_encoding", "The file isn't UTF-8 text. Save it as CSV UTF-8 and try again.");
        }
    }

    private static string Quote(char separator) => separator is ',' or ';' ? $" A value that holds a {(separator == ',' ? "comma" : "semicolon")} itself needs quotation marks around it." : "";

    [GeneratedRegex(@"^\W*(?:grand |sub[- ]?)?(?:totals?|sum)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Total();
    [GeneratedRegex(@"^(?:[-£$€]?[\d.,]+|[A-Z]{1,2}\d{4,}|\d{1,4}[-/]\d{1,2}[-/]\d{1,4})$", RegexOptions.CultureInvariant)]
    private static partial Regex Data();
    public static bool LooksLikeData(string cell) => Data().IsMatch(cell.Trim());

    /// <summary>"age=34" in every place: the name stands beside each value, so the first line isn't one with names.</summary>
    public static bool Pairs(string[] cells) => cells.Length > 1 && cells.All(c => c.IndexOf('=') > 0);

    /// <summary>The names of the columns, whichever format they came from.</summary>
    public static Problem? CheckNames(string[] header, Datasets.Definition dataset)
    {
        header = [.. header.Select(h => h.Trim())];
        if (Pairs(header)) return new("no_header", "Each value stands behind its name, such as age=34. Verity can't read that yet. Put the names into the first line, and only the values below.");
        var duplicates = dataset.Columns.Where(c => header.Count(h => h == c) > 1).ToArray();
        if (duplicates.Length > 0)
            return new("duplicate_column", $"These columns appear more than once: {string.Join(", ", duplicates)}.");

        var missing = dataset.Columns.Except(header).ToArray();
        if (missing.Length == 0 && header.Length == dataset.Columns.Length)
            return null;

        var other = Datasets.All.FirstOrDefault(d => d != dataset && d.Columns.ToHashSet().SetEquals(header));
        if (other is not null)
            return new("wrong_dataset", $"This looks like a {other.Name} file, not {dataset.Name}.");

        if (Array.IndexOf(header, "") is >= 0 and var unnamed)
            return new("unnamed_column", $"Column {unnamed + 1} has no name.");
        if (header.Length > MaxColumns || header.Any(h => Encoding.UTF8.GetByteCount(h) > MaxNameBytes || h.Any(char.IsControl)))
            return new("invalid_header", $"A file can have at most {MaxColumns} columns, and each name has to be short text on one line.");
        if (header.GroupBy(h => h).FirstOrDefault(g => g.Count() > 1) is { } twice)
            return new("duplicate_column", $"Columns {Array.IndexOf(header, twice.Key) + 1} and {Array.LastIndexOf(header, twice.Key) + 1} have the same name.");

        // A person can say that every row has one category, such as motor. Everything else has to be somewhere in the file.
        var needed = missing.Except(dataset.Categories).ToArray();
        return needed.Length > 0 && header.All(dataset.Columns.Contains)
            ? new("missing_column", $"The header is missing: {string.Join(", ", needed)}. No other column could hold it.")
            : null;
    }
}
