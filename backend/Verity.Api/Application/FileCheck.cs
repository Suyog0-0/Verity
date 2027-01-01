using System.Text;
using System.Text.Json;
using Verity.Api.Domain;

namespace Verity.Api.Application;

/// <summary>
/// Finds out how a file is laid out: separated text, JSON or "Label: value" lines. It looks at the contents, never at the file's name.
/// If more than one reading fits, all of them are kept and a person chooses. Messages say where, and never quote the file.
/// If none fits every line, TextCheck looks for a table with some lines that don't fit.
/// The worker reads the file again its own way (read_job.py) and stops if it doesn't find the same number of records and columns.
/// </summary>
public static class FileCheck
{
    // A nested field is named by its path, so deeper ones would no longer be readable. It also keeps a hostile file from nesting without end.
    private const int MaxNesting = 8;
    private const int MaxText = 100_000; // as for a row of a CSV

    /// <param name="layout">Every way the file can be read, for the worker. Null for a CSV with exactly Verity's own columns.</param>
    /// <returns>null when the file is acceptable.</returns>
    public static CsvCheck.Problem? Run(Stream file, Datasets.Definition dataset, out object? layout)
    {
        layout = null;
        if (NotText(file) is { } other) return other;
        if (FirstByte(file) is (byte)'{' or (byte)'[')
        {
            var (wrong, records, names) = Json(file);
            wrong ??= CsvCheck.CheckNames(names, dataset);
            layout = wrong is null ? new { formats = new[] { new { kind = "json", records, columns = names.Length } } } : null;
            return wrong;
        }

        var readings = new List<(CsvCheck.Reading Reading, object Format)>();
        foreach (var separator in ",;\t|^~")
        {
            file.Position = 0;
            var r = CsvCheck.Run(file, dataset, separator);
            if (separator == ',' && r.Exact && CsvCheck.Utf16(file) is null) return null;
            readings.Add((r, new { kind = "delimited", separator = separator.ToString(), records = r.Records, columns = r.Columns }));
        }
        var most = readings.MaxBy(r => r.Reading.Columns).Reading; // what the file most looks like, for the message
        file.Position = 0;
        var (notLabels, ways, labels) = Labels(file);
        if (notLabels is null && (notLabels = CsvCheck.CheckNames(labels, dataset)) is null)
            readings.AddRange(ways.Select(w => (new CsvCheck.Reading(null, labels.Length, w.Records, false), (object)new { kind = "labels", starts = w.Starts, records = w.Records, columns = labels.Length })));

        var good = readings.Where(r => r.Reading is { Problem: null, Columns: > 1 }).ToArray();
        if (good.Any(r => r.Reading.Exact)) good = [good.First(r => r.Reading.Exact)];
        if (good.Length > 0)
        {
            layout = new { formats = good.Select(r => r.Format) };
            return null;
        }
        if (TextCheck.Find(file, dataset) is { Length: > 0 } found)
        {
            layout = new { formats = found };
            return null;
        }
        return most.Columns < 2 && labels.Length > 0 ? notLabels ?? Unknown : most.Problem ?? Unknown;
    }

    private static readonly CsvCheck.Problem Unknown = new("unknown_format",
        "Verity can't tell how this file is laid out. It reads text with commas, semicolons, tabs, vertical bars, ^, ~ or spaces between the values, columns that are lined up, JSON, and lines like \"Label: value\".");

    /// <summary>Files that are often taken for a CSV. Saying what they are helps more than "not UTF-8".</summary>
    private static CsvCheck.Problem? NotText(Stream file)
    {
        Span<byte> first = stackalloc byte[4];
        file.Position = 0;
        first = first[..file.ReadAtLeast(first, 4, throwOnEndOfStream: false)];
        file.Position = 0;
        return first.StartsWith("PK\u0003\u0004"u8) || first.StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0])
                ? new("unknown_format", "This is a workbook or an archive, not a text file. Open it in your spreadsheet program and save the sheet as CSV UTF-8.")
            : null;
    }

    private static int FirstByte(Stream file)
    {
        int b;
        do b = file.ReadByte(); while (b is 0xEF or 0xBB or 0xBF or ' ' or '\t' or '\r' or '\n');
        file.Position = 0;
        return b;
    }

    // ---------- Label: value ----------

    /// <summary>
    /// One value on each line. A record ends at a blank line, or starts where the first label comes again. Both are tried, and if they
    /// give different records, both are offered.
    /// </summary>
    private static (CsvCheck.Problem? Problem, (string Starts, int Records)[] Ways, string[] Names) Labels(Stream file)
    {
        var names = new List<string>();
        HashSet<string> block = [], since = [];
        int number = 0, blocks = 0, starts = 0;
        CsvCheck.Problem? blockProblem = null, startProblem = null;
        var (same, bare) = (true, true); // bare: every line has several colons, and no blank after one. Then they stand between values
        using var reader = CsvCheck.Text(file);
        try
        {
            while (ReadLine(reader) is { } line)
            {
                number++;
                var text = line.Trim();
                if (text.Contains('\0') || text.Length > MaxText)
                    return (new("invalid_labels", $"Line {number} is too long or holds binary data."), [], [.. names]);
                if (text.Length == 0 || text.Length > 2 && "-=_*".Contains(text[0]) && text.All(c => c == text[0]))
                {
                    block.Clear();
                    continue;
                }
                bare &= text.Count(c => c == ':') > 1 && !text.Contains(": ");
                var colon = text.IndexOf(':');
                var name = colon < 0 ? "" : text[..colon].Trim();
                if (name.Length == 0)
                    return (new("invalid_labels", $"Line {number} has no label. Each line needs the form \"Label: value\", with a blank line between records."), [], [.. names]);
                if (!names.Contains(name)) names.Add(name);
                if (names.Count > CsvCheck.MaxColumns)
                    return (new("invalid_header", $"A file can have at most {CsvCheck.MaxColumns} different labels."), [], [.. names]);

                var again = new CsvCheck.Problem("duplicate_field", $"Line {number} repeats a label of the same record. Verity doesn't choose between two values.");
                bool opens = block.Count == 0, first = name == names[0];
                same &= opens == first;
                if (opens) blocks++;
                if (first) { starts++; since.Clear(); }
                if (!block.Add(name)) blockProblem ??= again;
                if (!since.Add(name)) startProblem ??= again;
            }
        }
        catch (DecoderFallbackException)
        {
            return (new("invalid_encoding", "The file isn't UTF-8 text. Save it as UTF-8 and try again."), [], []);
        }
        if (bare && number > 2) return (new("invalid_labels", "Every line has several colons, so they aren't the ends of labels."), [], [.. names]);
        if (blockProblem is not null && startProblem is not null) return (blockProblem, [], [.. names]);
        return (null, [.. new[] { ("blank", blocks, blockProblem), ("label", starts, startProblem) }.Where(w => w.Item3 is null).Take(same ? 1 : 2).Select(w => (w.Item1, w.Item2))], [.. names]);
    }

    /// <summary>Like StreamReader.ReadLine, but it stops collecting when a line is too long, so a 50 MB line never fills the memory.</summary>
    private static string? ReadLine(StreamReader reader)
    {
        if (reader.Peek() < 0) return null;
        var line = new StringBuilder();
        for (int c; (c = reader.Read()) >= 0 && c != '\n';)
        {
            if (c == '\r')
            {
                if (reader.Peek() == '\n') reader.Read();
                break;
            }
            if (line.Length <= MaxText) line.Append((char)c);
        }
        return line.ToString();
    }

    // ---------- JSON ----------

    /// <summary>
    /// A list of records, records one after another, or one object that holds nothing but a list of records. A nested field is named by its
    /// path, such as address.city. A list inside a record is refused, because no fixed rule says which entry counts.
    /// </summary>
    private static (CsvCheck.Problem? Problem, int Records, string[] Names) Json(Stream file)
    {
        var names = new List<string>();
        var state = new JsonReaderState(new JsonReaderOptions { AllowMultipleValues = true });
        var buffer = new byte[4 * MaxText];
        var walk = new Walk(names);
        int left = 0, lines = 0;
        if (file.ReadByte() == 0xEF) file.Position = 3; else file.Position = 0; // the mark some programs write in front of UTF-8
        try
        {
            while (true)
            {
                var read = file.Read(buffer, left, buffer.Length - left);
                var filled = left + read;
                var reader = new Utf8JsonReader(buffer.AsSpan(0, filled), read == 0, state);
                while (reader.Read())
                    if (walk.Next(ref reader) is { } wrong)
                        return (new(wrong.Code, $"Line {lines + 1 + buffer.AsSpan(0, (int)reader.TokenStartIndex).Count((byte)'\n')}: {wrong.Reason}"), 0, []);
                var used = (int)reader.BytesConsumed;
                if (read == 0) break;
                if (used == 0 && filled == buffer.Length)
                    return (new("invalid_json", $"Line {lines + 1}: a value is too long."), 0, []);
                lines += buffer.AsSpan(0, used).Count((byte)'\n');
                buffer.AsSpan(used, filled - used).CopyTo(buffer);
                (left, state) = (filled - used, reader.CurrentState);
            }
        }
        catch (JsonException e)
        {
            return (new("invalid_json", $"Line {(e.LineNumber ?? 0) + 1} isn't valid JSON. Check its quotation marks, commas and brackets."), 0, []);
        }
        catch (InvalidOperationException) // GetString, for bytes or escapes that aren't text
        {
            return (new("invalid_encoding", "The file holds characters that aren't valid UTF-8 text."), 0, []);
        }
        return walk.Records == 0 ? (new("empty_file", "The file has no records."), 0, []) : (null, walk.Records, [.. names]);
    }

    private sealed class Walk(List<string> names)
    {
        private readonly Stack<string> _prefixes = new(); // one for each open object of the current record
        private readonly HashSet<string> _seen = [];
        private string _path = "";
        private bool _list, _wrapped, _closed;

        public int Records { get; private set; }

        public CsvCheck.Problem? Next(ref Utf8JsonReader reader)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    if (_prefixes.Count == 0)
                    {
                        if (_closed) return After;
                        Records++;
                        _seen.Clear();
                        _prefixes.Push("");
                        return null;
                    }
                    if (_prefixes.Count > MaxNesting) return new("unsupported_structure", $"fields are nested more than {MaxNesting} levels deep.");
                    _prefixes.Push(_path + ".");
                    return null;

                case JsonTokenType.StartArray:
                    if (_list || _closed || _prefixes.Count > 1 || Records > _prefixes.Count || _seen.Count > 1)
                        return _closed && _prefixes.Count == 0 ? After : new("unsupported_structure", "a record holds a list. Verity can't tell which entry to use, so every field needs one value.");
                    if (_prefixes.Count == 1) // the only thing in the first object so far: a wrapper around the records
                    {
                        _wrapped = true;
                        _prefixes.Clear();
                        Records = 0;
                    }
                    _list = true;
                    return null;

                case JsonTokenType.EndArray:
                    (_list, _closed) = (false, true);
                    return null;

                case JsonTokenType.EndObject:
                    if (_prefixes.Count > 0) _prefixes.Pop(); // else it is the wrapper
                    return null;

                case JsonTokenType.PropertyName:
                    if (_prefixes.Count == 0) return new("unsupported_structure", "there is more beside the list of records. Keep only the list.");
                    var key = reader.GetString()!;
                    if (key.Trim().Length == 0) return new("unnamed_column", "a field has no name.");
                    _path = _prefixes.Peek() + (key.AsSpan().IndexOfAny('.', '"') >= 0 ? $"\"{key.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"" : key);
                    return _seen.Add(_path) ? null : new("duplicate_field", "a field comes twice in the same record. Verity doesn't choose between two values.");

                default:
                    if (_prefixes.Count == 0) return _closed ? After : new("unsupported_structure", "there is a value outside a record. Each record needs named fields.");
                    if (reader.TokenType == JsonTokenType.String && reader.GetString()!.Contains('\0')) return new("invalid_json", "a value holds binary data.");
                    if (names.Contains(_path)) return null;
                    names.Add(_path);
                    return names.Count > CsvCheck.MaxColumns ? new("invalid_header", $"the records have more than {CsvCheck.MaxColumns} different fields.") : null;
            }
        }

        private CsvCheck.Problem After => new("unsupported_structure", _wrapped ? "there is more beside the list of records. Keep only the list." : "there is more after the list of records. Keep only one list.");
    }
}
