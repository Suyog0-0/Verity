using System.Globalization;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application;

/// <summary>
/// Where Verity stops with one provider. The numbers come only from the settings, because a provider can change its free plan at any time: read its page, and choose less than it gives.
/// Units are what the provider counts for a day: neurons at Cloudflare, tokens at Groq. Null: this provider has no such limit.
/// </summary>
public sealed record AiLimits(double UnitsPerDay, int RequestsPerMinute, int? RequestsPerDay = null, int? TokensPerMinute = null)
{
    /// <summary>Null if one of them is missing or isn't a number above zero. Then nobody is asked.</summary>
    public static AiLimits? Cloudflare(IConfiguration config) =>
        Read(config, "AI_CLOUDFLARE_NEURONS_PER_DAY", "AI_CLOUDFLARE_REQUESTS_PER_MINUTE") is [var units, var minute] ? new(units, minute) : null;
    public static AiLimits? Groq(IConfiguration config) =>
        Read(config, "AI_GROQ_TOKENS_PER_DAY", "AI_GROQ_REQUESTS_PER_MINUTE", "AI_GROQ_REQUESTS_PER_DAY", "AI_GROQ_TOKENS_PER_MINUTE") is [var units, var minute, var day, var tokens] ? new(units, minute, day, tokens) : null;

    private static int[]? Read(IConfiguration config, params string[] names)
    {
        int[] all = [.. names.Select(n => int.TryParse(config[n], NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0)];
        return all.All(n => n > 0) ? all : null;
    }
}

/// <summary>
/// What is left at one provider. One object for each, shared by cleaning, Ask and all people, because the provider counts the whole account.
/// Room is reserved before a call for its longest reply, and corrected afterwards. A call whose size nobody reports stays counted in full. A day is any 24 hours, so it holds whenever the provider's day begins.
/// </summary>
// shortcut: it lives in memory, so a restart forgets it and a second copy of the API counts for itself. Move it into the database before real calls. The provider's own "used up" is the last word until then.
public sealed class AiQuota(AiLimits? limits, TimeProvider clock)
{
    public sealed class Use { internal DateTimeOffset At; internal int Tokens; internal double Units; }

    private static readonly TimeSpan Day = TimeSpan.FromDays(1), Minute = TimeSpan.FromMinutes(1), Window = TimeSpan.FromMinutes(5), Pause = TimeSpan.FromMinutes(10), Trial = TimeSpan.FromSeconds(30);
    private readonly Lock _lock = new();
    private readonly List<Use> _uses = [];
    private readonly List<DateTimeOffset> _failures = [];
    private DateTimeOffset _closedUntil, _pausedUntil;
    private bool _paused, _keyRejected;

    /// <summary>Takes room for a call, or says why there is none.</summary>
    public (Use? Use, AiFault? Why) Reserve(int tokens, double units)
    {
        lock (_lock)
        {
            var now = clock.GetUtcNow();
            _uses.RemoveAll(u => u.At <= now - Day);
            var minute = _uses.Where(u => u.At > now - Minute).ToList();
            AiFault? why = _keyRejected ? AiFault.KeyRejected
                : limits is null || now < _closedUntil || _uses.Sum(u => u.Units) + units > limits.UnitsPerDay || _uses.Count >= limits.RequestsPerDay ? AiFault.UsedUp
                : now < _pausedUntil ? AiFault.Paused
                : minute.Count >= limits.RequestsPerMinute || minute.Sum(u => u.Tokens) + tokens > limits.TokensPerMinute ? AiFault.RateLimited
                : null;
            if (why is not null) return (null, why);
            if (_paused) _pausedUntil = now + Trial; // one call tries it again, the others wait for what it finds
            var use = new Use { At = now, Tokens = tokens, Units = units };
            _uses.Add(use);
            return (use, null);
        }
    }

    /// <summary>The call was never made.</summary>
    public void Release(Use use) { lock (_lock) _uses.Remove(use); }

    /// <summary>The provider answered, whatever the answer is worth. Sizes only if it reported them.</summary>
    public void Worked(Use use, int? tokens, double? units)
    {
        lock (_lock)
        {
            (use.Tokens, use.Units) = (tokens ?? use.Tokens, units ?? use.Units);
            _failures.Clear();
            (_paused, _pausedUntil) = (false, default);
        }
    }

    /// <summary>What a failure means for the next calls. Null: it took too long.</summary>
    public void Failed(AiFault? fault, TimeSpan? retryAfter = null)
    {
        lock (_lock)
        {
            var now = clock.GetUtcNow();
            if (fault == AiFault.KeyRejected) _keyRejected = true; // until the API starts again, with another key
            if (fault == AiFault.UsedUp) Close(new(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero)); // Cloudflare's day ends at 00:00 UTC
            if (fault == AiFault.RateLimited) Close(now + (retryAfter is { } wait && wait > TimeSpan.Zero ? wait < Day ? wait : Day : Minute));
            if (fault is not (null or AiFault.Unreachable or AiFault.ServerError)) return;
            _failures.RemoveAll(f => f <= now - Window);
            _failures.Add(now);
            if (_paused || _failures.Count >= 3) (_paused, _pausedUntil) = (true, now + Pause);
        }
    }

    private void Close(DateTimeOffset until) { if (until > _closedUntil) _closedUntil = until; }
}
