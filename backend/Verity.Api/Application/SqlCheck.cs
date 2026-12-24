using System.Text.RegularExpressions;

namespace Verity.Api.Application;

/// <summary>A query that must not run. The reason is logged; the person sees a general message.</summary>
public sealed class QueryRejected(string reason) : Exception(reason);

/// <summary>
/// A second look at the SQL that AskSql writes. It was made for SQL written by an AI model, and stays so that a mistake in AskSql, or
/// a later way to make queries, still can't reach anything else (docs/learn/phase-6.md). It splits the text into tokens and accepts
/// only what is listed here, so anything unknown is refused. It doesn't have to be a full parser: Postgres
/// still checks the grammar, the plan and the reader's rights afterwards.
/// </summary>
public static partial class SqlCheck
{
    public const int MaxLength = 4000;
    private const int MaxTextJoins = 8; // each one can double a text, so a chain of them could build gigabytes

    private static HashSet<string> Words(string list) => [.. list.Split(' ', StringSplitOptions.RemoveEmptyEntries)];

    private static readonly HashSet<string> Views = Words("customers policies claims");
    private static readonly HashSet<string> Columns = Words(
        "customer_id age age_group gender region join_date policy_id type premium start_date end_date claim_id claim_date amount status");
    private static readonly HashSet<string> Functions = Words(
        """
        count sum avg min max stddev percentile_cont row_number rank dense_rank lag lead ntile round ceil floor abs width_bucket
        date_trunc extract date_part age make_date make_interval to_char lower upper trim length substring concat coalesce nullif greatest least cast
        """.ReplaceLineEndings(" "));
    private static readonly HashSet<string> Types = Words("int bigint numeric text date timestamp interval");
    private static readonly HashSet<string> Fields = Words("year quarter month week day dow isodow doy epoch");
    private static readonly HashSet<string> Keywords = Words(
        """
        with select distinct from where group by having order asc desc nulls first last limit offset as on using
        join inner left right full outer cross union all intersect except and or not in is null like ilike between exists
        case when then else end over partition rows range preceding following unbounded current row filter within true false current_date
        """.ReplaceLineEndings(" "));
    // Unknown words are refused anyway. These could otherwise pass as a name the query gives to something.
    // From system_user on: functions that take a whole row, which Postgres would also call when written "c.to_json".
    private static readonly HashSet<string> Banned = Words(
        """
        recursive into for update set reset discard copy call do lock listen notify prepare execute insert delete merge create alter drop
        truncate grant revoke table values lateral tablesample only window fetch returning collate operator array materialized natural
        user current_user session_user current_role current_catalog current_schema current_time current_timestamp localtime localtimestamp ask
        system_user any_value array_agg json_agg json_agg_strict jsonb_agg jsonb_agg_strict json_build_array json_build_object jsonb_build_array
        jsonb_build_object to_json to_jsonb row_to_json hash_record record_out record_send any_out anyelement_out anynonarray_out anycompatible_out
        anycompatiblenonarray_out num_nulls num_nonnulls quote_literal quote_nullable
        """.ReplaceLineEndings(" "));
    // Keywords that Postgres would treat as a function (or row) if a bracket followed.
    private static readonly HashSet<string> NotBeforeBracket = Words("left right row rows range first last current end null true false current_date");
    private static readonly HashSet<string> EndsFrom = Words("where group having order limit offset union intersect except select");

    private enum Kind { Word, Text, Number, Symbol }
    private readonly record struct Token(Kind Kind, string Value, int Start, int End);

    [GeneratedRegex(@"\G(?:(?<word>[A-Za-z_][A-Za-z0-9_]*)|(?<text>'(?:[^']|'')*')|(?<number>\$[1-9][0-9]?(?![0-9])|[0-9]+(?:\.[0-9]+)?|\.[0-9]+)|(?<symbol>::|<>|!=|<=|>=|\|\||[=<>+\-*/%(),.]))", RegexOptions.CultureInvariant)]
    private static partial Regex Lexer { get; }

    /// <summary>Returns the query, ready to run inside brackets, or throws <see cref="QueryRejected"/>.</summary>
    public static string Validate(string sql)
    {
        sql = sql.Trim();
        if (sql.EndsWith(';')) sql = sql[..^1].TrimEnd();
        if (sql.Length is 0 or > MaxLength) throw new QueryRejected($"The query must have between 1 and {MaxLength} characters.");
        var tokens = Tokenize(sql);
        if (tokens[0].Value is not ("select" or "with")) throw new QueryRejected("The query must be one SELECT.");

        var names = NamesGivenIn(tokens, out var ctes);
        string At(int i) => i >= 0 && i < tokens.Count ? tokens[i].Value : "";
        var brackets = new Stack<(string Opener, bool InFrom)>();
        var opener = "";     // the word before the bracket we're in: "extract", "cast", ...
        var joins = 0;       // of texts
        var inFrom = false;  // between FROM and the next clause, at this bracket level

        for (var i = 0; i < tokens.Count; i++)
        {
            var (kind, value, _, _) = tokens[i];
            if (kind == Kind.Symbol)
            {
                if (value == "(") { brackets.Push((opener, inFrom)); opener = At(i - 1); inFrom = false; }
                else if (value == ")")
                {
                    if (!brackets.TryPop(out var outer)) throw new QueryRejected("The brackets don't match.");
                    (opener, inFrom) = outer;
                }
                else if ((value == "||" || (value == "," && opener == "concat")) && ++joins > MaxTextJoins) throw new QueryRejected($"Join at most {MaxTextJoins} pieces of text.");
                else if (value == "," && inFrom) throw new QueryRejected("Join tables with JOIN ... ON, not with a comma.");
                else if (value == "::" && !Types.Contains(At(i + 1))) throw new QueryRejected($"Casts may only use: {string.Join(", ", Types)}.");
                continue;
            }
            if (kind != Kind.Word) continue;

            if (At(i - 1) == ".") { CheckMember(i); continue; }
            if (value == "ask")
            {
                if (At(i + 1) != "." || !Views.Contains(At(i + 2))) throw new QueryRejected("Only ask.customers, ask.policies and ask.claims exist.");
                continue;
            }
            if (value.StartsWith("pg_", StringComparison.Ordinal) || Banned.Contains(value)) throw new QueryRejected($"\"{value}\" isn't allowed.");
            if (At(i - 1) == "::" || (At(i - 1) == "as" && opener == "cast"))
            {
                if (!Types.Contains(value)) throw new QueryRejected($"Casts may only use: {string.Join(", ", Types)}.");
                continue;
            }
            if (Keywords.Contains(value))
            {
                if (At(i + 1) == "(" && NotBeforeBracket.Contains(value)) throw new QueryRejected($"The function \"{value}\" isn't allowed.");
                // "extract(year from d)", "substring(x from 2)" and "trim(both from x)" use the word without reading a table
                if (value == "join" || (value == "from" && opener is not ("extract" or "substring" or "trim"))) { CheckSource(i + 1); inFrom = true; }
                else if (EndsFrom.Contains(value)) inFrom = false;
                continue;
            }
            if (opener == "extract" && At(i - 1) == "(" && Fields.Contains(value)) continue;
            if (Types.Contains(value) && i + 1 < tokens.Count && tokens[i + 1].Kind == Kind.Text) continue; // date '2025-01-01'
            if (At(i + 1) == "(")
            {
                if (!Functions.Contains(value)) throw new QueryRejected($"The function \"{value}\" isn't allowed. Allowed: {string.Join(", ", Functions)}.");
                continue;
            }
            if (!Columns.Contains(value) && !names.Contains(value)) throw new QueryRejected($"\"{value}\" isn't a column of the views or a name given in the query.");
        }
        CheckCounts(tokens);
        if (brackets.Count > 0) throw new QueryRejected("The brackets don't match.");
        return sql;

        void CheckMember(int i)
        {
            if (At(i - 2) == "ask") return; // the view name, checked with "ask"
            // Postgres reads "(x).name" and "a.b.name" as a call of the function name, whatever the query itself calls that.
            if (i < 2 || tokens[i - 2].Kind != Kind.Word || At(i - 3) == "." && At(i - 4) != "ask") throw new QueryRejected("Before a dot, write only the name of a view or its alias.");
            if (At(i + 1) == "(") throw new QueryRejected($"\"{At(i - 2)}.{At(i)}\" isn't an allowed function.");
            if (!Columns.Contains(At(i)) && !names.Contains(At(i))) throw new QueryRejected($"\"{At(i)}\" isn't a column of the views.");
        }

        // What follows FROM or JOIN: a sub-query, one of the views, or a WITH name from this query.
        void CheckSource(int i)
        {
            if (At(i) == "(" && At(i + 1) is "select" or "with") return;
            if (At(i) == "ask" || (ctes.Contains(At(i)) && At(i + 1) is not ("." or "("))) return;
            throw new QueryRejected("Read only from ask.customers, ask.policies, ask.claims, a sub-query, or a WITH name defined in the same query.");
        }
    }

    /// <summary>Safe but wrong: count(status = 'paid') counts every row, true or false. Models do write it, and the answer looks fine.</summary>
    private static void CheckCounts(List<Token> tokens)
    {
        for (var i = 0; i + 1 < tokens.Count; i++)
        {
            if (tokens[i].Value != "count" || tokens[i + 1].Value != "(") continue;
            for (int j = i + 2, depth = 1; j < tokens.Count && depth > 0; j++)
            {
                if (tokens[j].Value == "case") break;
                depth += tokens[j].Value switch { "(" => 1, ")" => -1, _ => 0 };
                if (depth > 0 && tokens[j].Value is "=" or "<>" or "!=" or "<" or ">" or "<=" or ">=" or "in" or "like" or "ilike" or "between" or "is" or "and" or "or" or "not")
                    throw new QueryRejected("count(condition) counts every row, whether the condition is true or not. Use count(*) filter (where condition).");
            }
        }
    }

    private static List<Token> Tokenize(string sql)
    {
        var tokens = new List<Token>();
        for (var at = 0; at < sql.Length;)
        {
            if (char.IsAsciiLetterOrDigit(sql[at]) || !(sql[at] is ' ' or '\t' or '\r' or '\n'))
            {
                var match = Lexer.Match(sql, at);
                if (!match.Success) throw new QueryRejected(sql[at] == '"' ? "Don't use double quotes. Name results in snake_case." : $"The character \"{sql[at]}\" isn't allowed.");
                var kind = match.Groups["word"].Success ? Kind.Word : match.Groups["text"].Success ? Kind.Text : match.Groups["number"].Success ? Kind.Number : Kind.Symbol;
                var token = new Token(kind, kind == Kind.Word ? match.Value.ToLowerInvariant() : match.Value, at, at + match.Length);
                if (tokens is [.., var last] && last.End == at)
                {
                    if (last.Kind != Kind.Symbol && kind != Kind.Symbol) throw new QueryRejected("Put a space between words, numbers and text."); // 1e5, e'\x41', 'a'b
                    if ((last.Value, token.Value) is ("-", "-") or ("/", "*")) throw new QueryRejected("Comments aren't allowed.");
                }
                tokens.Add(token);
                at += match.Length;
            }
            else at++;
        }
        return tokens;
    }

    /// <summary>Names the query itself introduces: "x as (" is a WITH name, "... as x", "ask.claims x" and "(...) x" are aliases.</summary>
    private static HashSet<string> NamesGivenIn(List<Token> tokens, out HashSet<string> ctes)
    {
        var names = new HashSet<string>();
        var with = new HashSet<string>();
        for (var i = 1; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != Kind.Word || Keywords.Contains(tokens[i].Value)) continue;
            var before = tokens[i - 1].Value;
            if (i + 2 < tokens.Count && tokens[i + 1].Value == "as" && tokens[i + 2].Value == "(" && before is "with" or ",") { with.Add(tokens[i].Value); names.Add(tokens[i].Value); }
            else if (before is "as" or ")" || (i > 2 && tokens[i - 2].Value == "." && tokens[i - 3].Value == "ask")) names.Add(tokens[i].Value);
        }
        for (var i = 1; i < tokens.Count; i++) // "from totals t", where totals is a WITH name
            if (tokens[i].Kind == Kind.Word && !Keywords.Contains(tokens[i].Value) && with.Contains(tokens[i - 1].Value)) names.Add(tokens[i].Value);
        ctes = with;
        return names;
    }
}
