using System.Text;
using Microsoft.VisualBasic.FileIO;
using Verity.Api.Domain;

namespace Verity.Api.Application;

/// <summary>
/// Checks a CSV's encoding, header and shape. It never judges the values (that is Phase 4) and never changes the
/// file. Messages don't quote the file: in a CSV without a header, the first line is somebody's record.
/// </summary>
public static class CsvCheck
{
    public sealed record Problem(string Code, string Reason);

    // One row of the largest dataset is about 100 characters on one line. The parser below re-reads a quoted value from
    // its start for every line in it, so without a limit one stray quotation mark in a big file would keep it busy for hours.
    private const int MaxRowCharacters = 100_000;
    private const int MaxRowLines = 100;

    /// <returns>null when the file is acceptable.</returns>
    public static Problem? Run(Stream csv, Datasets.Definition dataset)
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);
        using var reader = new StreamReader(csv, utf8, detectEncodingFromByteOrderMarks: false);
        try
        {
            if (HasEndlessRow(csv, utf8))
                return new("invalid_csv", "A row is longer than 100 lines or 100,000 characters. Check the file for a quotation mark that is never closed.");
            csv.Position = 0;
            using var parser = new TextFieldParser(reader) { Delimiters = [","], HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
            if (parser.ReadFields() is not { } header)
                return new("empty_file", "The file is empty.");
            if (CheckHeader(header, dataset) is { } problem)
                return problem;

            var rows = 0;
            while (parser.ReadFields() is { } fields)
            {
                rows++;
                if (fields.Length != header.Length)
                    return new("invalid_csv", $"Data row {rows} has {fields.Length} values, but the header has {header.Length} columns.");
                if (fields.Any(f => f.Contains('\0')))
                    return new("invalid_csv", "The file contains binary data, so it isn't a CSV text file.");
            }
            return rows == 0 ? new("empty_file", "The file has a header but no data rows.") : null;
        }
        catch (MalformedLineException e)
        {
            return new("invalid_csv", $"Line {e.LineNumber} isn't valid CSV. Check its quotation marks.");
        }
        catch (DecoderFallbackException)
        {
            return new("invalid_encoding", "The file isn't UTF-8 text. Save it as CSV UTF-8 and try again.");
        }
    }

    private static bool HasEndlessRow(Stream csv, Encoding encoding)
    {
        using var reader = new StreamReader(csv, encoding, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var (buffer, quoted, characters, lines) = (new char[81920], false, 0, 0);
        for (int read; (read = reader.Read(buffer)) > 0;)
            foreach (var c in buffer.AsSpan(0, read))
            {
                if (c == '"') quoted = !quoted;
                else if (c is '\n' or '\r')
                {
                    if (quoted) lines++;
                    else (characters, lines) = (0, 0);
                }
                if (++characters > MaxRowCharacters || lines > MaxRowLines) return true;
            }
        return false;
    }

    private static Problem? CheckHeader(string[] header, Datasets.Definition dataset)
    {
        var duplicates = dataset.Columns.Where(c => header.Count(h => h == c) > 1).ToArray();
        if (duplicates.Length > 0)
            return new("duplicate_column", $"These columns appear more than once: {string.Join(", ", duplicates)}.");

        var missing = dataset.Columns.Except(header).ToArray();
        if (missing.Length == 0 && header.Length == dataset.Columns.Length)
            return null;

        var other = Datasets.All.FirstOrDefault(d => d != dataset && d.Columns.ToHashSet().SetEquals(header));
        if (other is not null)
            return new("wrong_dataset", $"This looks like a {other.Name} file, not {dataset.Name}.");
        return missing.Length > 0
            ? new("missing_column", $"The header is missing: {string.Join(", ", missing)}.")
            : new("unexpected_column", $"The header has {header.Length - dataset.Columns.Length} column(s) that a {dataset.Name} file shouldn't have.");
    }
}
