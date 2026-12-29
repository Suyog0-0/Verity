using System.Globalization;
using System.Text.RegularExpressions;
using Npgsql;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application;

/// <summary>
/// Where Verity stops with one account at a provider. The numbers come only from the settings, because a provider can change its free plan at any time: read its page, and choose less than it gives.
/// Units are what the provider counts for a day: neurons at Cloudflare, tokens at Groq. Null: this provider has no such limit.
/// </summary>
/// <param name="Pool">A name for the account, such as "main". Every copy of the API that uses the same account needs the same name and the same numbers. Never a key.</param>
public sealed partial record AiLimits(string Pool, double UnitsPerDay, int RequestsPerMinute, int? RequestsPerDay = null, int? TokensPerMinute = null)
{
    /// <summary>Null if the name is missing, or a number is missing or isn't above zero. Then nobody is asked.</summary>
    public static AiLimits? Cloudflare(IConfiguration config) =>
        Read(config, "AI_CLOUDFLARE_NEURONS_PER_DAY", "AI_CLOUDFLARE_REQUESTS_PER_MINUTE") is [var units, var minute] && Name(config["AI_CLOUDFLARE_POOL"]) is { } pool ? new(pool, units, minute) : null;
    public static AiLimits? Groq(IConfiguration config) =>
        Read(config, "AI_GROQ_TOKENS_PER_DAY", "AI_GROQ_REQUESTS_PER_MINUTE", "AI_GROQ_REQUESTS_PER_DAY", "AI_GROQ_TOKENS_PER_MINUTE") is [var units, var minute, var day, var tokens] && Name(config["AI_GROQ_POOL"]) is { } pool ? new(pool, units, minute, day, tokens) : null;

    private static string? Name(string? pool) => pool is not null && PoolName().IsMatch(pool) ? pool : null;
    [GeneratedRegex(@"^[a-z0-9-]{1,40}\z")] private static partial Regex PoolName(); // as in the database

    private static int[]? Read(IConfiguration config, params string[] names)
    {
        int[] all = [.. names.Select(n => int.TryParse(config[n], NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0)];
        return all.All(n => n > 0) ? all : null;
    }
}

/// <summary>
/// One account at a provider, shared by cleaning, Ask and all people. What was used is in the database (app.reserve_ai_quota), so it survives a restart and every copy of the API sees it. Nothing here counts in its place.
/// Only the provider's health lives in memory: a pause after failures, and a rejected key, which a restart with another key cures. Forgetting them costs a few refused calls, and those are counted.
/// </summary>
public sealed class AiQuota(string provider, AiLimits? limits, TimeProvider clock)
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(5), Pause = TimeSpan.FromMinutes(10), Trial = TimeSpan.FromSeconds(30);
    private readonly Lock _lock = new();
    private readonly List<DateTimeOffset> _failures = [];
    private DateTimeOffset _pausedUntil;
    private bool _paused, _keyRejected;

    /// <summary>Why this provider can't be asked now, before anybody looks at the count. Null: it can.</summary>
    public AiFault? Closed()
    {
        lock (_lock)
        {
            var now = clock.GetUtcNow();
            if (_keyRejected) return AiFault.KeyRejected;
            if (limits is null) return AiFault.UsedUp;
            if (now < _pausedUntil) return AiFault.Paused;
            if (_paused) _pausedUntil = now + Trial; // one call tries it again, the others wait for what it finds
            return null;
        }
    }

    /// <summary>Takes room for a call that <paramref name="connection"/> has just recorded, in the same transaction. Anything but "ok": roll both back.</summary>
    public async Task<string> ReserveAsync(NpgsqlConnection connection, Guid call, int tokens, double units, CancellationToken ct) => limits is null ? "used_up" :
        (await connection.QueryAsync("select app.reserve_ai_quota($1, $2, $3, $4, $5, $6, $7::int, $8::int)", r => r.GetString(0), ct,
            call, $"{provider}:{limits.Pool}", tokens, units, limits.UnitsPerDay, limits.RequestsPerMinute, limits.RequestsPerDay, limits.TokensPerMinute))[0];

    /// <summary>Puts the real size in place of the reservation, or closes the account for a while. Without a call to this, all of the reservation stays counted.</summary>
    public static Task SettleAsync(NpgsqlConnection connection, Guid call, int? tokens, double? units, TimeSpan? close, CancellationToken ct) =>
        connection.ExecuteAsync("select app.settle_ai_quota($1, $2::int, $3::float8, $4::int)", ct, call, tokens, units, close is { } wait ? (int)Math.Ceiling(wait.TotalSeconds) : null);

    /// <summary>The provider answered, whatever the answer is worth.</summary>
    public void Worked()
    {
        lock (_lock)
        {
            _failures.Clear();
            (_paused, _pausedUntil) = (false, default);
        }
    }

    /// <summary>What a failure means for the next calls. Null: it took too long. Returns how long the account is closed for everybody, if the provider said so.</summary>
    public TimeSpan? Failed(AiFault? fault, TimeSpan? retryAfter = null)
    {
        lock (_lock)
        {
            var now = clock.GetUtcNow();
            if (fault == AiFault.KeyRejected) _keyRejected = true; // until the API starts again, with another key
            if (fault is null or AiFault.Unreachable or AiFault.ServerError)
            {
                _failures.RemoveAll(f => f <= now - Window);
                _failures.Add(now);
                if (_paused || _failures.Count >= 3) (_paused, _pausedUntil) = (true, now + Pause);
            }
            return fault switch
            {
                AiFault.UsedUp => now.UtcDateTime.Date.AddDays(1) - now.UtcDateTime, // Cloudflare's page: its day ends at 00:00 UTC. Nobody else sends this
                AiFault.RateLimited => retryAfter is { } wait && wait > TimeSpan.Zero ? wait < TimeSpan.FromDays(1) ? wait : TimeSpan.FromDays(1) : TimeSpan.FromMinutes(1),
                _ => null,
            };
        }
    }
}
