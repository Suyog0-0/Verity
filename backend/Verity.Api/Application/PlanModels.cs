using System.Text.Json;

namespace Verity.Api.Application;

/// <summary>What a person has to decide during a preparation: open questions, the plan, and the cleaned result. For the batch's current revision.</summary>
/// <param name="RunId">Null until a worker has picked the batch up.</param>
/// <param name="Status">The run's own status. A person's turn is any status that starts with awaiting.</param>
/// <param name="CanDecide">Whether this account is on the approvers list. The database checks again on every decision.</param>
/// <param name="CanAnswer">Answers may change until a worker starts on them.</param>
/// <param name="Plan">The newest plan, whole. Null before the first one.</param>
/// <param name="Outputs">Every cleaned result, newest first. Each belongs to one plan version and needs its own approval.</param>
/// <param name="Versions">Every version so far, newest first, with what was decided about it. None is ever changed or removed.</param>
public sealed record PlanView(Guid? RunId, string? Status, bool CanDecide, bool CanAnswer, QuestionView[] Questions, PlanVersion? Plan, PlanVersion[] Versions, OutputVersion[] Outputs);

/// <param name="Body">The worker's question: title, why, effect, choices and counts. Written by fixed rules, not by AI.</param>
/// <param name="Answers">Newest first. The first one counts.</param>
public sealed record QuestionView(Guid Id, string Key, bool Required, JsonElement Body, AnswerView[] Answers);

/// <param name="Says">What the answer does, in words.</param>
/// <param name="Typed">The person's own words, if they wrote instead of choosing.</param>
public sealed record AnswerView(int Version, JsonElement Decision, string? Says, string? Typed, DateTimeOffset AnsweredAt);

/// <param name="Origin">first, answers (made or changed by a person's answers) or repair (a check failed after cleaning).</param>
/// <param name="Plan">Only on the newest version.</param>
public sealed record PlanVersion(int Version, string Hash, string Origin, DateTimeOffset CreatedAt, JsonElement? Plan, JsonElement? Facts, PlanDecision? Decision);

/// <param name="Hash">The fingerprint of the manifest, which holds the fingerprint of every cleaned file. An approval is for this.</param>
/// <param name="Manifest">What was cleaned, counted and set aside, and by which plan and code. Only on the result of the newest plan. Holds no storage path.</param>
public sealed record OutputVersion(int PlanVersion, string Hash, DateTimeOffset CreatedAt, JsonElement? Manifest, PlanDecision? Decision);

/// <param name="InvalidatedBy">answer_changed, new_plan or output_returned. Null while the decision stands.</param>
public sealed record PlanDecision(Guid Id, string Decision, string? Comment, DateTimeOffset DecidedAt, DateTimeOffset? InvalidatedAt, string? InvalidatedBy);
