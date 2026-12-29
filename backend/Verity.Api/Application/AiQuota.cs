using System.Globalization;
using System.Text.RegularExpressions;
using Npgsql;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application;

/// <summary>
/// Where Verity stops with one account at a provider. The numbers come only from the settings, because a provider can change its free plan at any time: read its page, and choose less than it gives.
/// Units are what the provider counts for a day: neurons at Cloudflare, tokens at Groq. Null: this provider has no such limit.
/// </summary>
/// <param name="Pool">A name for the account, such as "main". Every copy of the API needs the same name and the same numbers. Another name later is refused, or its count would begin at zero. Never a key.</param>
/// <param name="ShortSeconds">What "a minute" means for this provider.</param>
/// <param name="LongSeconds">What "a day" means for this provider.</param>
public sealed partial record AiLimits(string Pool, double UnitsPerDay, int RequestsPerMinute, int? RequestsPerDay = null, int? TokensPerMinute = null, int ShortSeconds = 60, int LongSeconds = 86_400)
{
    private const int Highest = 10_000_000; // far above every free plan: more is a slip of the finger

    /// <summary>Null if the name or a number is missing, or one makes no sense. Then nobody is asked.</summary>
    public static AiLimits? Cloudflare(IConfiguration config) =>
        Read(config, "CLOUDFLARE", "NEURONS_PER_DAY", "REQUESTS_PER_MINUTE") is var (pool, n, shorter, longer) ? new(pool, n[0], n[1], null, null, shorter, longer) : null;
    public static AiLimits? Groq(IConfiguration config) =>
        Read(config, "GROQ", "TOKENS_PER_DAY", "REQUESTS_PER_MINUTE", "REQUESTS_PER_DAY", "TOKENS_PER_MINUTE") is var (pool, n, shorter, longer) ? new(pool, n[0], n[1], n[2], n[3], shorter, longer) : null;

    [GeneratedRegex(@"^[a-z0-9-]{1,40}\z")] private static partial Regex PoolName(); // as in the database

    private static (string Pool, int[] Numbers, int Short, int Long)? Read(IConfiguration config, string provider, params string[] names)
    {
        int Number(string name, string? missing = null) => int.TryParse(config[$"AI_{provider}_{name}"] ?? missing, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
        int[] all = [.. names.Select(n => Number(n))];
        // Only these two have a value of their own: it is what the names of the others say
        var (shorter, longer) = (Number("SHORT_WINDOW_SECONDS", "60"), Number("LONG_WINDOW_SECONDS", "86400"));
        return config[$"AI_{provider}_POOL"] is { } pool && PoolName().IsMatch(pool) && all.All(n => n is > 0 and <= Highest)
            && shorter is > 0 and <= 3_600 && longer >= shorter && longer <= 2_678_400 /* 31 days: how long the database keeps a use */ ? (pool, all, shorter, longer) : null;
    }
}

/// <summary>
/// One account at a provider, shared by cleaning, Ask and all people. What was used, the pauses after failures and a rejected key are in the database (app.reserve_ai_quota), so they survive a restart and every copy of the API sees them.
/// Nothing is kept here, and nothing takes the database's place.
/// </summary>
public sealed class AiQuota(string provider, AiLimits? limits, TimeProvider clock)
{
    /// <summary>Takes room for a call that <paramref name="connection"/> has just recorded, in the same transaction. Anything but "ok": roll both back.</summary>
    /// <param name="tokens">The likely size, for the limit of a minute.</param>
    /// <param name="units">The largest size, for the limit of a day.</param>
    public async Task<string> ReserveAsync(NpgsqlConnection connection, Guid call, int tokens, double units, CancellationToken ct) => limits is null ? "used_up" :
        (await connection.QueryAsync("select app.reserve_ai_quota($1, $2, $3, $4, $5, $6, $7::int, $8::int, $9, $10)", r => r.GetString(0), ct,
            call, $"{provider}:{limits.Pool}", tokens, units, limits.UnitsPerDay, limits.RequestsPerMinute, limits.RequestsPerDay, limits.TokensPerMinute, limits.ShortSeconds, limits.LongSeconds))[0];

    /// <summary>What came of a call. A real size takes the place of the reservation. Without one, or without a call to this, all of it stays counted.</summary>
    public static Task SettleAsync(NpgsqlConnection connection, Guid call, int? tokens, double? units, (string? Health, TimeSpan? Close) means, CancellationToken ct) =>
        connection.ExecuteAsync("select app.settle_ai_quota($1, $2::int, $3::float8, $4::int, $5)", ct, call, tokens, units, means.Close is { } wait ? (int)Math.Ceiling(wait.TotalSeconds) : null, means.Health);

    /// <summary>What a failure says about the provider, and how long the account is closed for everybody, if the provider said so. Null: it took too long.</summary>
    public (string? Health, TimeSpan? Close) Failed(AiFault? fault, TimeSpan? retryAfter = null)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return fault switch
        {
            AiFault.KeyRejected => ("key_rejected", null),
            AiFault.UsedUp => (null, now.Date.AddDays(1) - now), // Cloudflare's page: its day ends at 00:00 UTC. Nobody else sends this
            AiFault.RateLimited => ("failed", retryAfter is { } wait && wait > TimeSpan.Zero ? wait < TimeSpan.FromDays(1) ? wait : TimeSpan.FromDays(1) : TimeSpan.FromMinutes(1)),
            null or AiFault.Unreachable or AiFault.ServerError or AiFault.Busy => ("failed", null),
            _ => (null, null), // about this request, not about the provider
        };
    }
}
