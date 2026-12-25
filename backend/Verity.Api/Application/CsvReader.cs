using System.Text;

namespace Verity.Api.Application;

/// <summary>
/// Reads CSV rows in one pass. It gives the same values as .NET's TextFieldParser (except that a blank line inside a
/// quoted value is kept), which was the slowest part of showing a
/// review and which re-reads a quoted value from its start for every line in it.
/// </summary>
public sealed class CsvReader(TextReader source, char separator = ',')
{
    public sealed class RowTooLongException : Exception;
    public sealed class MalformedException(int line) : Exception
    {
        public int Line => line;
    }

    // One row of the largest dataset is about 100 characters on one line. Without a limit, a quotation mark that is
    // never closed would pull the rest of a big file into memory.
    private const int MaxRowCharacters = 100_000;
    private const int MaxRowLines = 100;

    private readonly char[] _buffer = new char[16384];
    private readonly StringBuilder _text = new();
    private readonly List<string> _fields = [];
    private int _at, _length, _line = 1, _rowLine, _rowCharacters;

    /// <returns>The next row's values, or null at the end. Blank lines are skipped.</returns>
    public string[]? ReadRow()
    {
        while (Peek() >= 0)
        {
            (_rowLine, _rowCharacters) = (_line, 0);
            _fields.Clear();
            var blank = ReadField();
            while (Peek() == separator)
            {
                _at++;
                ReadField();
                blank = false;
            }
            EndLine(out _);
            if (!blank) return [.. _fields];
        }
        return null;
    }

    /// <returns>True when there was nothing but spaces.</returns>
    private bool ReadField()
    {
        _text.Clear();
        while (Peek() is >= 0 and not ('\n' or '\r') and var c && c != separator && char.IsWhiteSpace((char)c)) Take();
        if (Peek() == '"')
        {
            ReadQuoted();
            return false;
        }
        var blank = Peek() is -1 or '\n' or '\r';
        while (true)
        {
            var rest = _buffer.AsSpan(_at, _length - _at);
            var end = rest.IndexOfAny(separator, '\n', '\r');
            var part = end < 0 ? rest : rest[..end];
            Count(part.Length);
            _at += part.Length;
            if (end >= 0 && _text.Length == 0)
            {
                _fields.Add(new string(part));
                return blank;
            }
            _text.Append(part);
            if (end >= 0 || Peek() < 0) break;
        }
        _fields.Add(_text.ToString());
        return blank;
    }

    private void ReadQuoted()
    {
        _text.Clear();
        _at++;
        while (true)
        {
            switch (Peek())
            {
                case -1:
                    throw new MalformedException(_rowLine);
                case '\n' or '\r':
                    var first = _buffer[_at];
                    EndLine(out var pair);
                    _text.Append(first).Append(pair ? "\n" : "");
                    if (_line - _rowLine > MaxRowLines) throw new RowTooLongException();
                    break;
                case '"':
                    _at++;
                    if (Peek() == '"')
                    {
                        Take();
                        break;
                    }
                    while (Peek() is >= 0 and not ('\n' or '\r') and var c && c != separator)
                    {
                        if (!char.IsWhiteSpace((char)c)) throw new MalformedException(_rowLine);
                        _at++;
                    }
                    _fields.Add(_text.ToString());
                    return;
                default:
                    Take();
                    break;
            }
        }
    }

    private void EndLine(out bool pair)
    {
        pair = false;
        if (Peek() < 0) return;
        _line++;
        pair = _buffer[_at++] == '\r' && Peek() == '\n';
        if (pair) _at++;
    }

    private void Take()
    {
        Count(1);
        _text.Append(_buffer[_at++]);
    }

    private void Count(int characters)
    {
        if ((_rowCharacters += characters) > MaxRowCharacters) throw new RowTooLongException();
    }

    private int Peek()
    {
        if (_at == _length) (_at, _length) = (0, source.Read(_buffer));
        return _length == 0 ? -1 : _buffer[_at];
    }
}
