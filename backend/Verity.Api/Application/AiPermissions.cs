using System.Text.Json;
using Verity.Api.Domain;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application;

/// <param name="AllowedAt">When this person said yes to exactly this text. Null: they didn't, or took it back.</param>
/// <param name="First">It is for the model that is asked first. Without a yes to that one, no request begins.</param>
/// <param name="TakenBackAt">When they last took it back. Null: never, or they allowed it again.</param>
/// <param name="Open">It can be allowed now: the switch is on and a model is connected.</param>
public sealed record AiPermission(string Notice, string Purpose, string Provider, string Model, string Text, DateTimeOffset? AllowedAt, bool First, DateTimeOffset? TakenBackAt, bool Open);

/// <summary>
/// A person's own yes, for each use and each provider. A switch says that a use exists, and this says that this person wants it.
/// It decides nothing here: app.start_ai_call refuses every call without it.
/// </summary>
public sealed class AiPermissions(TenantDb db, IAiGateway ai, IEnumerable<AiRoute> routes)
{
    private readonly HashSet<(string, string, string)> _asked = [.. routes.SelectMany(r => new[] { r.First, r.Second }.OfType<AiModel>().Select(m => (DataSummary.Named(r.Purpose), m.Provider.Name, m.Provider.Model)))];
    private readonly HashSet<(string, string, string)> _first = [.. routes.Select(r => (DataSummary.Named(r.Purpose), r.First.Provider.Name, r.First.Provider.Model))];

    /// <summary>What can be allowed now, and what this person allowed or took back before, also if AI has been switched off since.</summary>
    public async Task<IReadOnlyList<AiPermission>> ListAsync(Guid user, CancellationToken ct) =>
        [.. (await db.RunAsync(user, c => c.QueryAsync(
            """
            select n.id, n.purpose, n.provider, n.model, n.body, p.given_at,
                   case when p.id is null then (select max(o.withdrawn_at) from app.ai_permissions o where o.notice_id = n.id and o.owner_id = app.current_user_id()) end
              from app.ai_notices n left join app.ai_permissions p on p.notice_id = n.id and p.owner_id = app.current_user_id() and p.withdrawn_at is null
             where n.ended_at is null order by n.purpose, n.created_at, n.id
            """, r => new AiPermission(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5), _first.Contains((r.GetString(1), r.GetString(2), r.GetString(3))),
                r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6), _asked.Contains((r.GetString(1), r.GetString(2), r.GetString(3))) && Purpose(r.GetString(1)) is { } p && ai.IsAvailable(p)), ct), ct))
            .Where(n => n.Open || n.AllowedAt is not null || n.TakenBackAt is not null)];

    public async Task<IReadOnlyList<AiPermission>> GiveAsync(Guid user, string notice, CancellationToken ct)
    {
        if ((await ListAsync(user, ct)).All(n => n.Notice != notice || !n.Open) || !(await db.RunAsync(user, c => c.QueryAsync("select app.give_ai_permission($1)", r => r.GetBoolean(0), ct, notice), ct))[0])
            throw ApiException.Conflict("notice_ended", "This text has changed since you opened it. Reload the page and read it again. Nothing was allowed.");
        return await ListAsync(user, ct);
    }

    public async Task<IReadOnlyList<AiPermission>> WithdrawAsync(Guid user, string purpose, CancellationToken ct)
    {
        if (Purpose(purpose) is null) throw ApiException.Invalid("unknown_purpose", "There is no such use of AI.");
        await db.RunAsync(user, c => c.QueryAsync("select app.withdraw_ai_permission($1)", r => r.GetInt32(0), ct, purpose), ct);
        return await ListAsync(user, ct);
    }

    /// <summary>For the services, before anything of a request is counted or begun.</summary>
    internal static ApiException Missing() => ApiException.Conflict("ai_not_allowed", "You haven’t allowed this use of AI. Nothing was sent.");

    private static AiPurpose? Purpose(string name) => Enum.GetValues<AiPurpose>().Cast<AiPurpose?>().FirstOrDefault(p => DataSummary.Named(p!) == name);
}
