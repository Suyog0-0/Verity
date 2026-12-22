using System.Text;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;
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
    private const int PreviewRows = 50;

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
        if (comment?.Length > CommentLimit) throw ApiException.Invalid("comment_too_long", $"Keep the comment under {CommentLimit} characters.");
        await RunAsync(user, "select app.decide_review($1, $2, $3, $4, $5)", ct, batchId, revision, runId, decision, comment ?? "");
        return await GetAsync(user, batchId, ct);
    }

    public async Task<ReviewView> RetryAsync(Guid user, Guid batchId, int revision, CancellationToken ct)
    {
        await RunAsync(user, "select app.retry_load($1, $2)", ct, batchId, revision);
        return await GetAsync(user, batchId, ct);
    }

    /// <summary>The first rows that were rewritten, before and after, and the first that were set aside. Read from private Storage; no path leaves the API.</summary>
    public async Task<RowsView> RowsAsync(Guid user, Guid batchId, Guid runId, string dataset, CancellationToken ct)
    {
        var columns = Datasets.All.FirstOrDefault(d => d.Name == dataset)?.Columns ?? throw ApiException.NotFound();
        var json = await db.RunAsync(user, async c => (await c.QueryAsync("select app.review_files(id)::text from app.runs where id = $1 and batch_id = $2",
            r => r.IsDBNull(0) ? null : r.GetString(0), ct, runId, batchId)).FirstOrDefault(), ct) ?? throw ApiException.NotFound();
        var files = JsonDocument.Parse(json).RootElement;
        string Path(string list, string key, string value) => files.GetProperty(list).EnumerateArray()
            .FirstOrDefault(f => f.GetProperty(key).GetString() == value) is { ValueKind: JsonValueKind.Object } file ? file.GetProperty("path").GetString()! : throw ApiException.NotFound();
        async Task<Stream> Open(string path) => await store.OpenAsync(path, ct)
            ?? throw ApiException.Conflict("result_missing", "The stored result couldn't be found, so its rows can't be shown.");

        await using var original = await Open(Path("inputs", "dataset", dataset));
        await using var clean = await Open(Path("outputs", "name", $"{dataset}.clean.csv"));
        await using var aside = await Open(Path("outputs", "name", $"{dataset}.set_aside.csv"));

        // Both files are in source order, so one pass over each is enough, and it stops at the last row shown.
        var changed = new List<ChangedRow>();
        using (var before = Rows(original, columns).GetEnumerator())
        {
            var at = 0;
            foreach (var row in Rows(clean, [.. columns, "source_row"]))
            {
                ct.ThrowIfCancellationRequested();
                var number = int.Parse(row[^1]);
                while (at < number && before.MoveNext()) at++;
                if (at == number && !before.Current.SequenceEqual(row[..^1])) changed.Add(new(number, before.Current, row[..^1]));
                if (changed.Count == PreviewRows) break;
            }
        }
        var setAside = Rows(aside, [.. columns, "source_row", "reason", "failed_check", "proposed"]).Take(PreviewRows)
            .Select(r => new SetAsideRow(int.Parse(r[^4]), r[..^4], r[^3], r[^2].Split('.').FirstOrDefault(columns.Contains), r[^1] is "" ? null : r[^1])).ToArray();
        return new RowsView(columns, PreviewRows, changed, setAside);
    }

    /// <summary>Data rows with their values in the order asked for, whatever order the file has.</summary>
    private static IEnumerable<string[]> Rows(Stream csv, string[] columns)
    {
        using var parser = new TextFieldParser(csv, Encoding.UTF8) { Delimiters = [","], HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
        var header = parser.ReadFields() ?? [];
        var order = columns.Select(c => Array.IndexOf(header, c)).ToArray();
        while (parser.ReadFields() is { } fields) yield return [.. order.Select(i => fields[i])];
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
