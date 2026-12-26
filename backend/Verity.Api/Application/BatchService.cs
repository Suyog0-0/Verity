using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Verity.Api.Domain;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application;

/// <summary>
/// Batches and uploads. Every method that changes something locks the batch row first (FOR UPDATE), so two
/// requests for the same batch run one after the other and each sees the other's result.
/// </summary>
public sealed class BatchService(TenantDb db, IObjectStore store, IConfiguration config, TimeProvider clock, ILogger<BatchService> log)
{
    private static readonly TimeSpan UploadLifetime = TimeSpan.FromMinutes(10);

    private sealed record BatchRow(Guid Id, string Status, int Revision, string[] Expected, DateTime CreatedAt, DateTime? SealedAt, string? Stage, string? HeldReason);
    private sealed record FileRow(Guid BatchId, string Dataset, string Status, int Revision, bool Recent, FileSummary File);
    private sealed record PendingUpload(Guid Id, string Dataset, int Revision, string ObjectPath, string Sha256, long SizeBytes, string Status);

    // ---------- Reading ----------

    /// <summary>The newest batches and their files' states, in two queries however many batches there are.</summary>
    public Task<BatchSummary[]> ListAsync(Guid user, CancellationToken ct) => db.RunAsync(user, async c =>
    {
        string[] loaded = [];
        var batches = await c.QueryAsync(
            $"""
            select {BatchColumns}, array(select distinct unnest(l.expected_datasets) from app.batches l where l.status = 'loaded')
              from app.batches b order by created_at desc limit 50
            """,
            r =>
            {
                loaded = r.GetFieldValue<string[]>(8);
                return ReadBatch(r);
            }, ct);
        // The newest file per batch, dataset and status: never more rows than that, however many were uploaded.
        var files = (await c.QueryAsync(
            """
            select distinct on (batch_id, dataset, status) batch_id, dataset, status, revision, created_at > now() - $2,
                   file_name, size_bytes, created_at, reject_reason
              from app.uploads where batch_id = any($1) and status <> 'superseded' order by batch_id, dataset, status, created_at desc
            """,
            r => new FileRow(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetBoolean(4),
                new FileSummary(r.GetString(5), r.GetInt64(6), r.GetDateTime(7), NullableText(r, 8))), ct,
            batches.Select(b => b.Id).ToArray(), UploadLifetime)).ToLookup(f => f.BatchId);

        return batches.Select(b =>
        {
            var datasets = StatesOf(b, files[b.Id].Select(f => (f.Dataset, f.Status, f.Revision)).ToArray(), loaded);
            FileSummary? File(string dataset, string status) => files[b.Id].FirstOrDefault(f => f.Dataset == dataset && f.Status == status)?.File;
            return new BatchSummary(b.Id, StatusOf(b, datasets), b.Revision, b.Expected, b.CreatedAt, b.SealedAt,
                [.. datasets.Select(d => d.State != "valid" && files[b.Id].Any(f => f.Dataset == d.Dataset && f.Status == "receiving" && f.Recent)
                    ? d with { State = "uploading", File = File(d.Dataset, "receiving") }
                    : d with { File = File(d.Dataset, d.State) })], b.Stage);
        }).ToArray();
    }, ct);

    public Task<BatchView> GetAsync(Guid user, Guid batchId, CancellationToken ct) =>
        db.RunAsync(user, async c => await ViewAsync(c, await BatchAsync(c, batchId, false, ct), ct), ct);

    public Task<List<NotificationView>> NotificationsAsync(Guid user, Guid batchId, CancellationToken ct) => db.RunAsync(user, async c =>
    {
        await BatchAsync(c, batchId, false, ct);
        return await c.QueryAsync(
            """
            select id, event_type, status, attempts, last_error, created_at, next_attempt_at, sent_at, dead_at
              from app.email_outbox where batch_id = $1 order by created_at
            """,
            r => new NotificationView(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetInt32(3), NullableText(r, 4),
                r.GetDateTime(5), r.GetDateTime(6), NullableDate(r, 7), NullableDate(r, 8)), ct, batchId);
    }, ct);

    /// <summary>The run for the batch's current revision, with counts only: the full details stay in the database.</summary>
    public Task<PreparationView> PreparationAsync(Guid user, Guid batchId, CancellationToken ct) => db.RunAsync(user, async c =>
    {
        var batch = await BatchAsync(c, batchId, false, ct);
        if (batch.Status == "collecting") throw ApiException.Conflict("not_sealed", "Finish the batch first. Preparation starts after that.");
        var run = (await c.QueryAsync(
            """
            select id, status, attempt - tries_from, plan_version, outcome_code, outcome_message, started_at, finished_at, report,
                   (select s.detail #> '{plan,rules}' from app.run_steps s where s.run_id = r.id and s.detail ->> 'hash' = r.plan_hash order by s.id desc limit 1),
                   exists (select 1 from app.approvals a where a.run_id = r.id and a.stage = 'plan' and a.plan_version = r.plan_version and a.decision = 'approved' and a.invalidated_at is null),
                   exists (select 1 from app.approvals a where a.run_id = r.id and a.stage = 'output' and a.plan_version = r.plan_version and a.decision = 'approved' and a.invalidated_at is null)
              from app.runs r where batch_id = $1 and revision = $2
            """,
            r => (Id: r.GetGuid(0), View: new PreparationView(r.GetString(1), r.GetInt32(2), r.IsDBNull(3) ? null : r.GetInt32(3), NullableText(r, 4),
                NullableText(r, 5), NullableDate(r, 6), NullableDate(r, 7), [], NullableJson(r, 8), NullableJson(r, 9), r.GetBoolean(10), r.GetBoolean(11))), ct, batchId, batch.Revision)).FirstOrDefault();
        if (run.View is null) return new PreparationView("queued", 0, null, null, null, null, null, [], null, null);

        var steps = await c.QueryAsync(
            """
            select status, started_at, finished_at, case
                     when detail is null or detail ? 'stopped' then null
                     when detail ? 'questions' then jsonb_build_object('questions', detail -> 'questions')
                     when status = 'profiling' then jsonb_build_object(
                       'rows', (select sum(v::int) from jsonb_path_query(detail, '$.datasets.*.rows') v),
                       'problems', (select coalesce(sum(v::int), 0) from jsonb_path_query(detail, '$.datasets.*.columns.*.problems.*') v)
                                 + (select coalesce(sum(v::int), 0) from jsonb_path_query(detail, '$.datasets.*.relationships.*') v)
                                 + (select coalesce(sum(v::int), 0) from jsonb_path_query(detail, '$.datasets.*.duplicate_rows') v))
                     when status = 'generating_rules' then jsonb_build_object('rules', jsonb_array_length(detail #> '{plan,rules}'),
                       'refused', jsonb_array_length(detail -> 'refused'), 'model', detail #> '{model,model}')
                     when status = 'validating_outputs' then jsonb_build_object('checks', jsonb_array_length(detail -> 'checks'),
                       'failed', (select count(*) from jsonb_array_elements(detail -> 'checks') k where k ->> 'passed' = 'false'))
                   end
              from app.run_steps where run_id = $1 and not (finished_at is not null and coalesce(detail ? 'stopped', false) and id < (select max(id) from app.run_steps where run_id = $1)) order by id
            """,
            r => new PreparationStep(r.GetString(0), r.GetDateTime(1), NullableDate(r, 2), NullableJson(r, 3)), ct, run.Id);
        return run.View with { Steps = steps };
    }, ct);

    // ---------- Batch lifecycle ----------

    /// <summary>Creates the batch, or changes what it expects while it's open. The caller picks the id, so a repeated request is harmless.</summary>
    public Task<BatchView> SaveAsync(Guid user, Guid batchId, string[]? expected, CancellationToken ct)
    {
        if (expected is null || expected.Length == 0 || expected.Any(name => Datasets.Find(name) is null))
            throw ApiException.Invalid("invalid_datasets", "Choose at least one of: customers, policies, claims.");
        var names = Datasets.All.Select(d => d.Name).Intersect(expected).ToArray(); // unique, in dependency order

        return db.RunAsync(user, async c =>
        {
            await c.ExecuteAsync("insert into app.batches (id, owner_id, expected_datasets) values ($1, $2, $3) on conflict (id) do nothing",
                ct, batchId, user, names);
            var batch = await BatchAsync(c, batchId, true, ct);
            if (!batch.Expected.SequenceEqual(names))
            {
                RequireOpen(batch);
                await c.ExecuteAsync("update app.batches set expected_datasets = $2, updated_at = now() where id = $1", ct, batchId, names);
            }
            return await ViewAsync(c, batch with { Expected = names }, ct);
        }, ct);
    }

    /// <summary>"Finish batch". Records batch_ready, the event that starts preparation, in the same transaction.</summary>
    public Task<BatchView> SealAsync(Guid user, Guid batchId, int revision, CancellationToken ct) => db.RunAsync(user, async c =>
    {
        var batch = await BatchAsync(c, batchId, true, ct);
        RequireRevision(batch, revision);
        RequireNoHold(batch);
        if (batch.Status != "collecting") return await ViewAsync(c, batch, ct); // already sealed: same answer, no second event

        var view = await ViewAsync(c, batch, ct);
        var missing = view.Datasets.Where(d => d.Expected && d.State != "valid").Select(d => d.Dataset).ToArray();
        if (missing.Length > 0)
            throw ApiException.Conflict("missing_files", $"Still needed before you can finish: a valid {string.Join(" and ", missing)} file.");
        var unmet = view.Datasets.Where(d => d.Expected).SelectMany(d => d.WaitingFor).Distinct().ToArray();
        if (unmet.Length > 0)
            throw ApiException.Conflict("missing_dependencies", $"These files depend on {string.Join(" and ", unmet)}, which isn't in this batch and hasn't been loaded before.");

        await c.ExecuteAsync("update app.batches set status = 'ready_for_processing', sealed_at = now(), updated_at = now() where id = $1", ct, batchId);
        var files = view.Datasets.Where(d => d.Expected).Select(d => new { dataset = d.Dataset, uploadId = d.Current!.Id, sha256 = d.Current.Sha256 });
        await EventAsync(c, user, batch, null, "batch_ready", $"batch_ready:{batchId}:{batch.Revision}", new { files }, ct);
        return await ViewAsync(c, await BatchAsync(c, batchId, false, ct), ct);
    }, ct);

    /// <summary>Reopens a sealed batch as the next revision. Accepted files stay current until they're replaced.</summary>
    public Task<BatchView> ReviseAsync(Guid user, Guid batchId, int revision, CancellationToken ct) => db.RunAsync(user, async c =>
    {
        var batch = await BatchAsync(c, batchId, true, ct);
        RequireRevision(batch, revision);
        if (batch.Status != "ready_for_processing")
            throw ApiException.Conflict("not_sealed", batch.Status == "loaded" ? "This batch is already loaded." : "This batch is already open for uploads.");

        batch = batch with { Status = "collecting", Revision = revision + 1, SealedAt = null, Stage = null };
        await c.ExecuteAsync("update app.batches set status = 'collecting', revision = $2, sealed_at = null, updated_at = now() where id = $1", ct, batchId, batch.Revision);
        await c.ExecuteAsync("update app.uploads set status = 'superseded' where batch_id = $1 and status = 'receiving'", ct, batchId);
        await EventAsync(c, user, batch, null, "batch_revised", $"batch_revised:{batchId}:{batch.Revision}", new { }, ct);
        return await ViewAsync(c, batch, ct);
    }, ct);

    // ---------- Uploads ----------

    /// <summary>Records the upload, then signs a URL for it. The row always exists before the file does.</summary>
    public async Task<UploadTicket> RequestUploadAsync(Guid user, Guid batchId, string? dataset, string? fileName, long sizeBytes, string? sha256, CancellationToken ct)
    {
        if (Datasets.Find(dataset) is not { } definition)
            throw ApiException.Invalid("unknown_dataset", "The dataset must be customers, policies or claims.");
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 255 || fileName.Any(char.IsControl) || !Datasets.FileTypes.Contains(Path.GetExtension(fileName).ToLowerInvariant()))
            throw ApiException.Invalid("file_type", $"Choose a file whose name ends in {string.Join(", ", Datasets.FileTypes[..^1])} or {Datasets.FileTypes[^1]}.");
        if (sizeBytes is < 1 or > Datasets.MaxFileBytes)
            throw ApiException.Invalid("file_size", "The file must be between 1 byte and 50 MB.");
        if (sha256 is not { Length: 64 } || !sha256.All(char.IsAsciiHexDigitLower))
            throw ApiException.Invalid("invalid_sha256", "The file's SHA-256 must be 64 lowercase hex characters.");

        var (id, path) = await db.RunAsync(user, async c =>
        {
            var batch = await BatchAsync(c, batchId, true, ct);
            RequireOpen(batch);
            if (!batch.Expected.Contains(definition.Name))
                throw ApiException.Conflict("dataset_not_expected", $"This batch doesn't expect a {definition.Name} file. Add it to the batch first.");

            // The same file again: reuse the row, so a retry can't create a second version.
            var same = await UploadsAsync(c, "batch_id = $1 and dataset = $2 and sha256 = $3 and size_bytes = $4 and status in ('valid', 'receiving') order by status desc",
                ct, batchId, definition.Name, sha256, sizeBytes);
            if (same.Count > 0)
                return (same[0].Id, same[0].Status == "valid" ? null : same[0].ObjectPath);

            await c.ExecuteAsync("update app.uploads set status = 'superseded' where batch_id = $1 and dataset = $2 and status = 'receiving'", ct, batchId, definition.Name);
            // The path is built only from ids we made. The user's file name is a label and never reaches storage.
            var uploadId = Guid.CreateVersion7();
            var objectPath = $"incoming/{user}/{batchId}/r{batch.Revision}/{uploadId}.csv";
            await c.ExecuteAsync(
                "insert into app.uploads (id, owner_id, batch_id, revision, dataset, file_name, object_path, sha256, size_bytes) values ($1, $2, $3, $4, $5, $6, $7, $8, $9)",
                ct, uploadId, user, batchId, batch.Revision, definition.Name, fileName, objectPath, sha256, sizeBytes);
            return (uploadId, (string?)objectPath);
        }, ct);

        return path is null
            ? new UploadTicket(id, null, SupabaseObjectStore.ContentType, null)
            : new UploadTicket(id, store.SignUpload(path, sizeBytes, UploadLifetime), SupabaseObjectStore.ContentType, clock.GetUtcNow().Add(UploadLifetime));
    }

    /// <summary>
    /// Checks the stored file, then records the outcome, the event and the email together. Safe to repeat: once an
    /// upload has an outcome, that outcome is returned and nothing new is written.
    /// </summary>
    public async Task<BatchView> CompleteUploadAsync(Guid user, Guid batchId, Guid uploadId, CancellationToken ct)
    {
        var upload = await db.RunAsync(user, async c =>
        {
            var batch = await BatchAsync(c, batchId, false, ct);
            var found = await UploadAsync(c, batchId, uploadId, ct);
            if (found.Status == "receiving") RequireCurrent(batch, found);
            return found;
        }, ct);

        // Reading 50 MB takes a while, so it happens outside any transaction. The state is checked again below.
        var (problem, layout) = upload.Status == "receiving" ? await InspectAsync(upload, ct) : default;

        return await db.RunAsync(user, async c =>
        {
            var batch = await BatchAsync(c, batchId, true, ct);
            var current = await UploadAsync(c, batchId, uploadId, ct);
            if (current.Status == "superseded")
                throw ApiException.Conflict("upload_superseded", "A newer upload or a batch revision replaced this one.");
            if (current.Status != "receiving") return await ViewAsync(c, batch, ct);
            RequireCurrent(batch, current);

            if (problem is not null)
            {
                await c.ExecuteAsync(
                    "update app.uploads set status = 'invalid', header_valid = $2, reject_code = $3, reject_reason = $4, validated_at = now() where id = $1",
                    ct, uploadId, HeaderVerdict(problem.Code), problem.Code, problem.Reason);
                log.LogInformation("Upload {UploadId} rejected: {Code}", uploadId, problem.Code);
                return await ViewAsync(c, batch, ct);
            }

            await c.ExecuteAsync("update app.uploads set status = 'superseded', superseded_by = $3 where batch_id = $1 and dataset = $2 and status = 'valid'",
                ct, batchId, current.Dataset, uploadId);
            await c.ExecuteAsync("update app.uploads set status = 'valid', header_valid = true, validated_at = now(), layout = $2 where id = $1", ct, uploadId, layout is null ? new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Jsonb } : Json(layout));

            var view = await ViewAsync(c, batch, ct);
            var details = new
            {
                batchId, revision = batch.Revision, dataset = current.Dataset, sizeBytes = current.SizeBytes, uploadedAt = clock.GetUtcNow(),
                missing = view.Datasets.Where(d => d.Expected && d.State != "valid").Select(d => d.Dataset),
            };
            await EventAsync(c, user, batch, uploadId, "upload_accepted", $"upload_accepted:{uploadId}", details, ct);
            await c.ExecuteAsync(
                """
                insert into app.email_outbox (owner_id, batch_id, event_type, dedupe_key, recipient, payload)
                values ($1, $2, 'upload_accepted', $3, $4, $5) on conflict (dedupe_key) do nothing
                """,
                ct, user, batchId, $"arrival:{uploadId}", config.Required("NOTIFY_EMAIL_TO"), Json(details));
            log.LogInformation("Upload {UploadId} accepted into batch {BatchId} revision {Revision}", uploadId, batchId, batch.Revision);
            return view;
        }, ct);
    }

    private async Task<(CsvCheck.Problem? Problem, object? Layout)> InspectAsync(PendingUpload upload, CancellationToken ct)
    {
        await using var stored = await store.OpenAsync(upload.ObjectPath, ct)
            ?? throw ApiException.Conflict("file_not_arrived", "The file hasn't reached storage yet. Upload it again.");
        // A temporary file that deletes itself keeps 50 MB out of memory.
        await using var copy = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        for (int read; (read = await stored.ReadAsync(buffer, ct)) > 0;)
        {
            if (copy.Length + read > upload.SizeBytes)
                return (new("size_mismatch", "The stored file is bigger than the file you selected."), null);
            hash.AppendData(buffer, 0, read);
            await copy.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        if (copy.Length != upload.SizeBytes)
            return (new("size_mismatch", "The stored file is smaller than the file you selected."), null);
        if (Convert.ToHexStringLower(hash.GetHashAndReset()) != upload.Sha256)
            return (new("sha256_mismatch", "The stored file isn't identical to the file you selected. Upload it again."), null);
        copy.Position = 0;
        return (FileCheck.Run(copy, Datasets.Find(upload.Dataset)!, out var layout), layout);
    }

    // ---------- Notifications ----------

    /// <summary>Gives a dead email five more attempts. The audit event keeps the old attempt count and error.</summary>
    public Task<Guid> RequeueAsync(Guid user, Guid notificationId, CancellationToken ct) => db.RunAsync(user, async c =>
    {
        var row = (await c.QueryAsync("select batch_id, status, attempts, last_error from app.email_outbox where id = $1 for update",
            r => new { Batch = r.GetGuid(0), Status = r.GetString(1), Attempts = r.GetInt32(2), Error = NullableText(r, 3) }, ct, notificationId))
            .FirstOrDefault() ?? throw ApiException.NotFound();
        if (ActivityService.Refusal(row.Status, row.Error) is { } refusal) throw ApiException.Conflict(refusal.Code, refusal.Message);
        var batch = await BatchAsync(c, row.Batch, false, ct);
        await EventAsync(c, user, batch, null, "notification_requeued", $"requeue:{notificationId}:{Guid.NewGuid()}",
            new { notificationId, previousAttempts = row.Attempts, previousError = row.Error }, ct);
        await c.ExecuteAsync("update app.email_outbox set status = 'pending', attempts = 0, next_attempt_at = now(), updated_at = now() where id = $1", ct, notificationId);
        return row.Batch;
    }, ct);

    // ---------- Rules ----------

    /// <summary>Only says why. The database refuses the change by itself, whoever asks.</summary>
    private static void RequireNoHold(BatchRow batch)
    {
        if (batch.HeldReason is not null)
            throw ApiException.Conflict("batch_on_hold", $"This batch is on hold, so it can't be changed or finished. Reason: {batch.HeldReason}");
    }

    private static void RequireOpen(BatchRow batch)
    {
        RequireNoHold(batch);
        if (batch.Status != "collecting")
            throw ApiException.Conflict("batch_sealed", "This batch is finished. Choose Revise batch before changing it.");
    }

    private static void RequireRevision(BatchRow batch, int revision)
    {
        if (batch.Revision != revision)
            throw ApiException.Conflict("stale_revision", $"This batch is now at revision {batch.Revision}. Refresh and try again.");
    }

    private static void RequireCurrent(BatchRow batch, PendingUpload upload)
    {
        RequireRevision(batch, upload.Revision);
        RequireOpen(batch);
    }

    /// <summary>True or false once the header was read; null when the check stopped before that.</summary>
    private static bool? HeaderVerdict(string code) => code switch
    {
        "duplicate_column" or "missing_column" or "wrong_dataset" or "no_header" or "unnamed_column" or "invalid_header" => false,
        _ => null,
    };

    // ---------- SQL helpers ----------

    /// <summary>For <see cref="ReadBatch"/>, from app.batches b. The one before the last is how far a finished batch is, so the list and the batch page can't disagree.</summary>
    private const string BatchColumns =
        """
        id, status, revision, expected_datasets, created_at, sealed_at, case when status = 'ready_for_processing' then
          (select coalesce((select case l.status when 'queued' then 'approved' when 'failed' then 'load_failed' else l.status end
                              from app.loads l where l.review_id = v.id order by l.created_at desc limit 1), v.decision, r.status)
             from app.runs r left join app.reviews v on v.run_id = r.id where r.batch_id = b.id and r.revision = b.revision) end, held_reason
        """;

    private static async Task<BatchRow> BatchAsync(NpgsqlConnection c, Guid id, bool forUpdate, CancellationToken ct) => (await c.QueryAsync(
        $"select {BatchColumns} from app.batches b where id = $1" + (forUpdate ? " for update" : ""),
        ReadBatch, ct, id))
        .FirstOrDefault() ?? throw ApiException.NotFound();

    private static async Task<PendingUpload> UploadAsync(NpgsqlConnection c, Guid batchId, Guid id, CancellationToken ct) =>
        (await UploadsAsync(c, "batch_id = $1 and id = $2", ct, batchId, id)).FirstOrDefault() ?? throw ApiException.NotFound();

    private static Task<List<PendingUpload>> UploadsAsync(NpgsqlConnection c, string where, CancellationToken ct, params object?[] args) => c.QueryAsync(
        "select id, dataset, revision, object_path, sha256, size_bytes, status from app.uploads where " + where,
        r => new PendingUpload(r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetString(4), r.GetInt64(5), r.GetString(6)), ct, args);

    private static Task<int> EventAsync(NpgsqlConnection c, Guid user, BatchRow batch, Guid? uploadId, string type, string dedupeKey, object payload, CancellationToken ct) => c.ExecuteAsync(
        """
        insert into app.events (owner_id, batch_id, upload_id, revision, type, dedupe_key, payload)
        values ($1, $2, $3, $4, $5, $6, $7) on conflict (dedupe_key) do nothing
        """,
        ct, user, batch.Id, new NpgsqlParameter { Value = (object?)uploadId ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid }, batch.Revision, type, dedupeKey, Json(payload));

    private static BatchRow ReadBatch(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetFieldValue<string[]>(3), r.GetDateTime(4), NullableDate(r, 5), NullableText(r, 6), NullableText(r, 7));

    /// <summary>
    /// The one place that decides a dataset's state, so the list and the batch page can't disagree. An accepted file
    /// carries over to later revisions. A rejected one matters only in the revision it was sent to.
    /// </summary>
    private static DatasetSummary[] StatesOf(BatchRow batch, (string Dataset, string Status, int Revision)[] uploads, ICollection<string> loaded)
    {
        bool Valid(string dataset) => uploads.Any(u => u.Dataset == dataset && u.Status == "valid");
        return Datasets.All.Select(d =>
        {
            var state = Valid(d.Name) ? "valid"
                : uploads.Any(u => u.Dataset == d.Name && u.Status == "invalid" && u.Revision == batch.Revision) ? "invalid" : "missing";
            var parentReady = d.Parent is null || loaded.Contains(d.Parent) || (batch.Expected.Contains(d.Parent) && Valid(d.Parent));
            return new DatasetSummary(d.Name, batch.Expected.Contains(d.Name), state, parentReady ? [] : [d.Parent!]);
        }).ToArray();
    }

    private static string StatusOf(BatchRow batch, DatasetSummary[] datasets)
    {
        var expected = datasets.Where(d => d.Expected).ToArray();
        return batch.HeldReason is not null ? "on_hold"
            : batch.Status != "collecting" ? batch.Status
            : expected.Any(d => d.State == "valid" && d.WaitingFor.Length > 0) ? "waiting_for_dependencies"
            : expected.All(d => d.State == "valid") ? "ready_to_seal"
            : "collecting";
    }

    private static async Task<BatchView> ViewAsync(NpgsqlConnection c, BatchRow batch, CancellationToken ct)
    {
        var uploads = await c.QueryAsync(
            """
            select id, dataset, revision, file_name, size_bytes, sha256, status, reject_code, reject_reason, superseded_by, created_at, validated_at, layout::text
              from app.uploads where batch_id = $1 order by created_at desc
            """,
            r => new UploadView(r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetInt64(4), r.GetString(5), r.GetString(6),
                NullableText(r, 7), NullableText(r, 8), r.IsDBNull(9) ? null : r.GetGuid(9), r.GetDateTime(10), NullableDate(r, 11), NullableJson(r, 12)), ct, batch.Id);
        var loaded = await c.QueryAsync("select distinct unnest(expected_datasets) from app.batches where status = 'loaded'", r => r.GetString(0), ct);

        var states = StatesOf(batch, uploads.Select(u => (u.Dataset, u.Status, u.Revision)).ToArray(), loaded);
        var datasets = states.Select(d => new DatasetView(d.Dataset, d.Expected, d.State, d.WaitingFor,
            uploads.FirstOrDefault(u => u.Dataset == d.Dataset && u.Status == "valid"))).ToArray();
        return new BatchView(batch.Id, StatusOf(batch, states), batch.Revision, batch.CreatedAt, batch.SealedAt, datasets, uploads, batch.Stage, batch.HeldReason);
    }

    private static NpgsqlParameter Json(object value) => new() { Value = JsonSerializer.Serialize(value, JsonSerializerOptions.Web), NpgsqlDbType = NpgsqlDbType.Jsonb };
    private static string? NullableText(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    private static JsonElement? NullableJson(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : JsonElement.Parse(r.GetString(i));
    private static DateTime? NullableDate(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetDateTime(i);
}
