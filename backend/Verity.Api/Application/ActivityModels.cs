using System.Text.Json;

namespace Verity.Api.Application;

/// <summary>One thing that happened, read from the record the work itself wrote. Nothing here is estimated.</summary>
/// <param name="Key">Stays the same for the life of the entry, so reading it twice can't show it twice.</param>
/// <param name="At">When it ended, or when it began if it's still going on.</param>
/// <param name="Worker">prepare, load or email. Null when a person or the website did it.</param>
/// <param name="Status">completed, running, failed, blocked, interrupted (the worker stopped) or cancelled (the batch moved on).</param>
/// <param name="Message">A sentence for a person. Never a stack trace, an address or a mail server's own words.</param>
/// <param name="Detail">Small facts: revision, stage, dataset, subject, rows.</param>
public sealed record ActivityEntry(
    string Key, DateTime At, DateTime? StartedAt, Guid BatchId, Guid? EmailId, string? Worker, string Type, string Status,
    int? Attempt, string? Message, JsonElement? Detail);

/// <param name="Next">Send it back as "before" to get the entries that follow. Null on the last page.</param>
public sealed record ActivityPage(IReadOnlyList<ActivityEntry> Entries, string? Next);

/// <param name="State">running, idle, offline (it reported before, but not lately) or unknown (it never reported). None of them says why.</param>
public sealed record WorkerView(string Name, string State, DateTime? StartedAt, DateTime? SeenAt);

/// <summary>Where a batch is now, and who has the next move.</summary>
/// <param name="Worker">The worker whose turn it is. Null when it's a person's.</param>
/// <param name="State">
/// running, waiting_worker, waiting_person, retry_scheduled, failed, blocked, cancelled or completed. Waiting for a person isn't a failure.
/// </param>
/// <param name="Stage">files, prepare, review or load, or during preparation the run's own status.</param>
public sealed record TaskView(
    Guid BatchId, int Revision, string? Worker, string Stage, string State, DateTime? Since, int Attempt, DateTime? RetryAt, DateTime? LastActivity, string? Message);

/// <param name="State">As in <see cref="TaskView"/>, or pending, not_needed (this batch didn't need it) or not_reached (something before it stopped).</param>
/// <param name="Seconds">Time worked, added up when a stage ran more than once.</param>
public sealed record StageView(string Key, string? Worker, string State, DateTime? StartedAt, DateTime? FinishedAt, double? Seconds);

public sealed record BatchActivity(TaskView Now, StageView[] Stages, Dictionary<string, int> Emails, ActivityPage History);

/// <param name="Emails">How many emails have each status in <see cref="EmailRow"/>.</param>
public sealed record ActivityOverview(IReadOnlyList<WorkerView> Workers, TaskView[] Tasks, Dictionary<string, int> Emails);

/// <param name="Status">queued, sending, retry, sent (the mail server accepted it, which isn't proof of delivery) or failed.</param>
/// <param name="Recipient">In full only when it's the reader's own address.</param>
/// <param name="Problem">What went wrong last, in a sentence.</param>
public sealed record EmailRow(
    Guid Id, string Subject, string Recipient, Guid BatchId, string Type, string Status, int Attempts,
    DateTime CreatedAt, DateTime? LastAttemptAt, DateTime? NextAttemptAt, DateTime? SentAt, string? Problem);

public sealed record EmailPage(IReadOnlyList<EmailRow> Emails, int Total, int Page, int PageSize, Dictionary<string, int> Counts);

/// <param name="Response">The worker's own label for the last problem. The mail server's words are never stored.</param>
/// <param name="ProblemKind">temporary, permanent, needs_fix (Verity's own mail settings) or unknown.</param>
/// <param name="RetryNote">Why it can or can't be sent again now.</param>
public sealed record EmailDetail(
    EmailRow Email, string? Response, string? ProblemKind, bool CanRetry, string RetryNote, IReadOnlyList<ActivityEntry> History);
