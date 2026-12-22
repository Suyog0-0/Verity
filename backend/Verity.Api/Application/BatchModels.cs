namespace Verity.Api.Application;

public sealed record UploadView(
    Guid Id, string Dataset, int Revision, string FileName, long SizeBytes, string Sha256, string Status,
    string? RejectCode, string? RejectReason, Guid? SupersededBy, DateTime CreatedAt, DateTime? ValidatedAt);

/// <param name="State">missing, invalid (a file was rejected in this revision and nothing valid exists) or valid.</param>
/// <param name="WaitingFor">Parent datasets that are neither accepted in this batch nor already loaded.</param>
public sealed record DatasetView(string Dataset, bool Expected, string State, string[] WaitingFor, UploadView? Current);

/// <param name="Status">
/// collecting, waiting_for_dependencies, ready_to_seal (all three worked out from the files while the batch is
/// open), ready_for_processing or loaded.
/// </param>
public sealed record BatchView(
    Guid Id, string Status, int Revision, DateTime CreatedAt, DateTime? SealedAt,
    DatasetView[] Datasets, IReadOnlyList<UploadView> Uploads);

/// <param name="State">As in <see cref="DatasetView"/>, or uploading when a file was started recently and hasn't been checked yet.</param>
/// <param name="File">The file that state is about. Null when it's missing.</param>
public sealed record DatasetSummary(string Dataset, bool Expected, string State, string[] WaitingFor, FileSummary? File = null);

public sealed record FileSummary(string FileName, long SizeBytes, DateTime CreatedAt, string? RejectReason);

/// <param name="Status">As in <see cref="BatchView"/>.</param>
public sealed record BatchSummary(
    Guid Id, string Status, int Revision, string[] ExpectedDatasets, DateTime CreatedAt, DateTime? SealedAt, DatasetSummary[] Datasets);

/// <param name="UploadUrl">Null when this exact file is already the accepted version, so nothing needs sending.</param>
public sealed record UploadTicket(Guid UploadId, string? UploadUrl, string ContentType, DateTimeOffset? ExpiresAt);

public sealed record NotificationView(
    Guid Id, string EventType, string Status, int Attempts, string? LastError,
    DateTime CreatedAt, DateTime NextAttemptAt, DateTime? SentAt, DateTime? DeadAt);
