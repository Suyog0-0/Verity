using System.Text.Json;

namespace Verity.Api.Application;

public sealed record UploadView(
    Guid Id, string Dataset, int Revision, string FileName, long SizeBytes, string Sha256, string Status,
    string? RejectCode, string? RejectReason, Guid? SupersededBy, DateTime CreatedAt, DateTime? ValidatedAt, JsonElement? Layout = null);

/// <param name="State">missing, invalid (a file was rejected in this revision and nothing valid exists) or valid.</param>
/// <param name="WaitingFor">Parent datasets that are neither accepted in this batch nor already loaded.</param>
public sealed record DatasetView(string Dataset, bool Expected, string State, string[] WaitingFor, UploadView? Current);

/// <param name="Status">
/// collecting, waiting_for_dependencies, ready_to_seal (all three worked out from the files while the batch is
/// open), on_hold (open, but an administrator stopped every change), ready_for_processing or loaded.
/// </param>
/// <param name="Stage">Where a finished batch is: its preparation's status, then rejected, approved, loading or load_failed. Null before a worker starts.</param>
public sealed record BatchView(
    Guid Id, string Status, int Revision, DateTime CreatedAt, DateTime? SealedAt,
    DatasetView[] Datasets, IReadOnlyList<UploadView> Uploads, string? Stage = null, string? HeldReason = null);

/// <param name="State">As in <see cref="DatasetView"/>, or uploading when a file was started recently and hasn't been checked yet.</param>
/// <param name="File">The file that state is about. Null when it's missing.</param>
public sealed record DatasetSummary(string Dataset, bool Expected, string State, string[] WaitingFor, FileSummary? File = null);

public sealed record FileSummary(string FileName, long SizeBytes, DateTime CreatedAt, string? RejectReason);

/// <param name="Status">As in <see cref="BatchView"/>.</param>
/// <param name="Stage">As in <see cref="BatchView"/>.</param>
public sealed record BatchSummary(
    Guid Id, string Status, int Revision, string[] ExpectedDatasets, DateTime CreatedAt, DateTime? SealedAt, DatasetSummary[] Datasets, string? Stage = null);

/// <param name="UploadUrl">Null when this exact file is already the accepted version, so nothing needs sending.</param>
public sealed record UploadTicket(Guid UploadId, string? UploadUrl, string ContentType, DateTimeOffset? ExpiresAt);

public sealed record NotificationView(
    Guid Id, string EventType, string Status, int Attempts, string? LastError,
    DateTime CreatedAt, DateTime NextAttemptAt, DateTime? SentAt, DateTime? DeadAt);

/// <summary>How the batch's current revision is being prepared (Phase 4). Read only: nothing here approves or loads data.</summary>
/// <param name="Status">queued until a worker picks the batch up, then the run's stage or its result. Every status that starts with awaiting is a person's turn.</param>
/// <param name="Attempt">Tries since a person last handed the run over.</param>
/// <param name="Report">Row counts, changes and reasons. Only once the run is ready for review.</param>
/// <param name="Rules">Every rule of the plan the run is using now, as it was frozen. A repair replaces the first plan.</param>
/// <param name="Approved">A person approved the plan the run is using now, and nothing withdrew that.</param>
/// <param name="OutputApproved">The same for the cleaned result of that plan.</param>
public sealed record PreparationView(
    string Status, int Attempt, int? PlanVersion, string? OutcomeCode, string? OutcomeMessage,
    DateTime? StartedAt, DateTime? FinishedAt, IReadOnlyList<PreparationStep> Steps, JsonElement? Report, JsonElement? Rules, bool Approved = false, bool OutputApproved = false);

/// <summary>A stage that was cut off is left out once another one followed it.</summary>
/// <param name="Facts">A few counts about what the stage found. Null while it's still working.</param>
public sealed record PreparationStep(string Status, DateTime StartedAt, DateTime? FinishedAt, JsonElement? Facts);

/// <summary>Every prepared revision of a batch, newest first, with its decision and loads.</summary>
/// <param name="CanDecide">Whether this account is on the approvers list. The database checks again on every decision.</param>
public sealed record ReviewView(bool CanDecide, ReviewedRun[] Runs);

/// <param name="Decision">approved, rejected, or null while nobody has decided.</param>
public sealed record ReviewedRun(
    Guid Id, int Revision, bool Current, string Status, DateTimeOffset? FinishedAt,
    string? Decision, string? Comment, DateTimeOffset? DecidedAt, LoadView[] Loads);

/// <param name="Status">queued, loading, loaded, failed or superseded.</param>
/// <param name="Counts">Per dataset: rows added, and identical rows that were already there. Only once loaded.</param>
public sealed record LoadView(
    string Status, int Attempt, Dictionary<string, LoadCount>? Counts, string? Message, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt);

public sealed record LoadCount(int Added, int AlreadyThere);

/// <summary>One page of a dataset's received rows, in file order, each with what became of it.</summary>
/// <param name="Total">How many rows match what was asked for, on all pages.</param>
/// <param name="Counts">For the whole dataset, whatever was asked for.</param>
public sealed record RowsView(string[] Columns, int Page, int PageSize, int Total, RowCounts Counts, IReadOnlyList<PreparedRow> Rows);

/// <param name="ChangedValues">Every value that differs from the uploaded file, spaces included. One row can have several.</param>
public sealed record RowCounts(int Unchanged, int Changed, int SetAside, int Duplicate, int ChangedValues);

/// <param name="Kind">unchanged, changed, set_aside or duplicate.</param>
/// <param name="After">Null for a row that isn't in the clean result.</param>
/// <param name="Column">The column that failed its check. Null for an exact copy, which is about the whole row.</param>
/// <param name="Proposed">A value the model suggested but wasn't sure enough about, which was not used. For an exact copy: the row it repeats.</param>
/// <param name="Line">Where the record starts in the uploaded file, when that isn't simply its row. Lines says it for each value; 0 means the file doesn't hold it.</param>
public sealed record PreparedRow(int Row, string Kind, string[] Before, string[]? After = null, string? Reason = null, string? Column = null, string? Proposed = null, int? Line = null, int[]? Lines = null);
