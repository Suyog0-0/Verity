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
    private const int MaxNameBytes = 100;

    /// <param name="Records">How many there are, when nothing is wrong.</param>
    /// <param name="Exact">The columns are exactly Verity's own.</param>
    public sealed record Reading(Problem? Problem, int Columns, int Records, bool Exact);

    public static StreamReader Text(Stream file) =>
        new(file, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: false, leaveOpen: true);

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
            columns = header.Length;
            if (columns == 1 && separator != ',') return null; // this separator isn't used in the file
            if (header.Any(h => Data().IsMatch(h.Trim())) && dataset.Columns.Except(header.Select(h => h.Trim())).Any())
                return new("no_header", "The first line looks like a record, not like the names of the columns. Add a line with the names.");
            if (CheckNames(header, dataset) is { } problem)
                return problem;

            var rows = 0;
            while (parser.ReadRow() is { } fields)
            {
                rows++;
                if (fields.Length != header.Length)
                    return new("invalid_csv", $"Data row {rows} has {fields.Length} values, but the header has {header.Length} columns.");
                if (fields.Any(f => f.Contains('\0')))
                    return new("invalid_csv", "The file contains binary data, so it isn't a CSV text file.");
            }
            if (rows == 0) return new("empty_file", "The file has a header but no data rows.");
            (records, exact) = (rows, header.Length == dataset.Columns.Length && !dataset.Columns.Except(header).Any());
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

    [GeneratedRegex(@"^(?:[-£$€]?[\d.,]+|[A-Z]{1,2}\d{4,}|\d{1,4}[-/]\d{1,2}[-/]\d{1,4})$", RegexOptions.CultureInvariant)]
    private static partial Regex Data();

    /// <summary>The names of the columns, whichever format they came from.</summary>
    public static Problem? CheckNames(string[] header, Datasets.Definition dataset)
    {
        header = [.. header.Select(h => h.Trim())];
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
