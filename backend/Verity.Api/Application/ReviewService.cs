using System.Text;
using System.Text.Json;
using Verity.Api.Domain;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application;

/// <summary>
/// A person's decision on a prepared result, and the load that follows an approval. The rules live in the database
/// (app.decide_review and app.retry_load), so they hold whatever this class or a client sends.
/// </summary>
public sealed class ReviewService(TenantDb db, IObjectStore store)
{
    public const int CommentLimit = 1000;
    public const int PageSize = 50;
    private static readonly string[] Kinds = ["unchanged", "changed", "set_aside", "duplicate"];

    public Task<ReviewView> GetAsync(Guid user, Guid batchId, CancellationToken ct) => db.RunAsync(user, async c =>
    {
        var json = (await c.QueryAsync(
            """
            select jsonb_build_object(
              'canDecide', exists (select 1 from app.approvers where user_id = $2),
              'runs', coalesce((select jsonb_agg(jsonb_build_object(
                'id', r.id, 'revision', r.revision, 'current', r.revision = b.revision, 'status', r.status, 'finishedAt', r.finished_at,
                'decision', v.decision, 'comment', v.comment, 'decidedAt', v.decided_at,
                'loads', coalesce((select jsonb_agg(jsonb_build_object('status', l.status, 'attempt', l.attempt, 'counts', l.counts, 'message', l.outcome_message,
                    'createdAt', l.created_at, 'finishedAt', l.finished_at) order by l.created_at desc) from app.loads l where l.review_id = v.id), '[]'))
                order by r.revision desc) from app.runs r left join app.reviews v on v.run_id = r.id where r.batch_id = b.id), '[]'))::text
              from app.batches b where b.id = $1
            """, r => r.GetString(0), ct, batchId, user)).FirstOrDefault() ?? throw ApiException.NotFound();
        return JsonSerializer.Deserialize<ReviewView>(json, JsonSerializerOptions.Web)!;
    }, ct);

    public async Task<ReviewView> DecideAsync(Guid user, Guid batchId, int revision, Guid runId, string? decision, string? comment, CancellationToken ct)
    {
        comment = comment?.Trim();
        if (decision is not ("approved" or "rejected")) throw ApiException.Invalid("invalid_decision", "Choose approved or rejected.");
        if (decision == "rejected" && string.IsNullOrEmpty(comment)) throw ApiException.Invalid("comment_required", "Say why you're rejecting this result.");
        if (comment?.Contains('\0') == true) throw ApiException.Invalid("invalid_comment", "The comment contains a character that can't be stored.");
        if (comment?.Length > CommentLimit) throw ApiException.Invalid("comment_too_long", $"Keep the comment under {CommentLimit} characters.");
        await RunAsync(user, "select app.decide_review($1, $2, $3, $4, $5)", ct, batchId, revision, runId, decision, comment ?? "");
        return await GetAsync(user, batchId, ct);
    }

    public async Task<ReviewView> RetryAsync(Guid user, Guid batchId, int revision, CancellationToken ct)
    {
        await RunAsync(user, "select app.retry_load($1, $2)", ct, batchId, revision);
        return await GetAsync(user, batchId, ct);
    }

    /// <summary>One page of what became of every received row. Read from private Storage; no path leaves the API.</summary>
    /// <param name="show">One kind of row, or null for all of them.</param>
    /// <param name="masked">Leaves out every value that wasn't changed and isn't why the row was set aside.</param>
    public async Task<RowsView> RowsAsync(Guid user, Guid batchId, Guid runId, string dataset, string? show, int page, bool masked, CancellationToken ct)
    {
        if (page < 1 || show is not null && !Kinds.Contains(show)) throw ApiException.Invalid("invalid_page", "Choose a page from 1 and a known kind of row.");
        var columns = Datasets.All.FirstOrDefault(d => d.Name == dataset)?.Columns ?? throw ApiException.NotFound();
        var json = await db.RunAsync(user, async c => (await c.QueryAsync("select app.review_files(id)::text from app.runs where id = $1 and batch_id = $2",
            r => r.IsDBNull(0) ? null : r.GetString(0), ct, runId, batchId)).FirstOrDefault(), ct) ?? throw ApiException.NotFound();
        var files = JsonElement.Parse(json);
        string Path(string list, string key, string value) => files.GetProperty(list).EnumerateArray()
            .FirstOrDefault(f => f.GetProperty(key).GetString() == value) is { ValueKind: JsonValueKind.Object } file ? file.GetProperty("path").GetString()! : throw ApiException.NotFound();
        async Task<Stream> Open(string path) => await store.OpenAsync(path, ct)
            ?? throw ApiException.Conflict("result_missing", "The stored result couldn't be found, so its rows can't be shown.");

        // A file with other columns: the worker also stored what each column was taken from, and from which line.
        var traced = files.GetProperty("outputs").EnumerateArray().Any(f => f.GetProperty("name").GetString() == $"{dataset}.source.csv");
        var first = traced ? Path("outputs", "name", $"{dataset}.source.csv") : Path("inputs", "dataset", dataset);
        var opening = new[] { first, Path("outputs", "name", $"{dataset}.clean.csv"), Path("outputs", "name", $"{dataset}.set_aside.csv") }.Select(Open).ToArray();
        try
        {
            await Task.WhenAll(opening);
        }
        catch
        {
            foreach (var file in opening.Where(o => o.IsCompletedSuccessfully)) await file.Result.DisposeAsync();
            throw;
        }
        await using var original = opening[0].Result;
        await using var clean = opening[1].Result;
        await using var aside = opening[2].Result;

        // All three files are in source order, so one pass over them is enough and only one page is kept in memory.
        // shortcut: every page reads the whole dataset again, so keep an index per run if files near the 50 MB limit become common.
        using var kept = Rows(clean, [.. columns, "source_row"]).GetEnumerator();
        using var removed = Rows(aside, [.. columns, "source_row", "reason", "failed_check", "proposed"]).GetEnumerator();
        var (moreKept, moreRemoved) = (kept.MoveNext(), removed.MoveNext());
        var (counts, values, number, rows) = (new int[Kinds.Length], 0, 0, new List<PreparedRow>());
        foreach (var source in Rows(original, traced ? [.. columns, "source_line", "value_lines"] : columns))
        {
            var before = source[..columns.Length];
            ct.ThrowIfCancellationRequested();
            number++;
            PreparedRow row;
            if (moreKept && int.Parse(kept.Current[^1]) == number)
            {
                var after = kept.Current[..^1];
                var different = before.Zip(after).Count(v => v.First != v.Second);
                values += different;
                row = new(number, different > 0 ? "changed" : "unchanged", before, after);
                moreKept = kept.MoveNext();
            }
            else if (moreRemoved && int.Parse(removed.Current[^4]) == number)
            {
                var r = removed.Current;
                row = new(number, r[^3] == "exact_duplicate" ? "duplicate" : "set_aside", before, null, r[^3], r[^2].Split('.').FirstOrDefault(columns.Contains), r[^1] is "" ? null : r[^1]);
                moreRemoved = removed.MoveNext();
            }
            else throw Unaccounted();
            if (traced) row = row with { Line = int.Parse(source[^2]), Lines = [.. source[^1].Split(' ').Select(int.Parse)] };
            var kind = Array.IndexOf(Kinds, row.Kind);
            counts[kind]++;
            var position = show is null ? number : show == row.Kind ? counts[kind] : 0;
            if (position > (page - 1L) * PageSize && position <= (long)page * PageSize) rows.Add(masked ? Mask(row, columns) : row);
        }
        if (moreKept || moreRemoved) throw Unaccounted();
        return new RowsView(columns, page, PageSize, show is null ? number : counts[Array.IndexOf(Kinds, show)], new(counts[0], counts[1], counts[2], counts[3], values), rows);

        // Better no answer than a row with the wrong label.
        static ApiException Unaccounted() => ApiException.Conflict("result_inconsistent", "The stored result doesn't account for every uploaded row, so its rows can't be shown.");
    }

    private static PreparedRow Mask(PreparedRow row, string[] columns)
    {
        string[] Hide(string[] values) => [.. values.Select((v, i) => v == "" || columns[i] == row.Column || row.After is { } after && after[i] != row.Before[i] ? v : "•••")];
        return row with { Before = Hide(row.Before), After = row.After is { } a ? Hide(a) : null };
    }

    /// <summary>Data rows with their values in the order asked for, whatever order the file has.</summary>
    private static IEnumerable<string[]> Rows(Stream csv, string[] columns)
    {
        using var reader = new StreamReader(csv, Encoding.UTF8);
        var parser = new CsvReader(reader);
        var header = parser.ReadRow() ?? [];
        var order = columns.Select(c => Array.IndexOf(header, c)).ToArray();
        while (parser.ReadRow() is { } fields) yield return [.. order.Select(i => fields[i])];
    }

    private async Task RunAsync(Guid user, string sql, CancellationToken ct, params object?[] args)
    {
        var answer = await db.RunAsync(user, async c => (await c.QueryAsync(sql, r => r.GetString(0), ct, args)).Single(), ct);
        if (answer != "ok") throw answer switch
        {
            "not_approver" => new ApiException(403, answer, "Your account isn't on the list of people who can approve or reject results."),
            "already_decided" => ApiException.Conflict(answer, "This result already has a decision, and a decision can't be changed."),
            "not_ready" => ApiException.Conflict(answer, "This batch has no checked result to decide on yet."),
            "not_failed" => ApiException.Conflict(answer, "There is no failed load to try again."),
            "stale" => ApiException.Conflict(answer, "The batch has changed since you opened it. Reload the page to see the latest result."),
            _ => ApiException.NotFound(),
        };
    }
}
