using System.Collections.Concurrent;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests.Benchmark;

/// <summary>A clock that only moves when a script says so. Every duration in a report of this harness comes from here and is simulated.</summary>
internal sealed class SimClock
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
}

internal enum Fault
{
    // Another provider may help
    Unreachable, ServerError, Busy, RequestsPerMinute, TokensPerMinute, DayUsedUp, TimedOut, InvalidReply, BreakerOpen,
    // Another provider must not be asked
    KeyRejected, SafetyRefusal, NotAllowed, NotTheirBatch, PrivacyRejected, Unsupported, BadInput, TooLarge, PersonalLimit, NotRecorded, PersonLeft, CallsUsedUp, OutOfTime,
}

/// <summary>What a fake provider throws in place of a reply.</summary>
internal sealed class FaultException(Fault fault) : Exception { public Fault Fault => fault; }

/// <summary>One scripted reply: how long it takes, and then its text or its failure.</summary>
internal sealed record Scripted(double Seconds, string? Text = null, Fault? Fault = null);

/// <summary>
/// What a provider gives away on its free plan, and where the benchmark stops before that. Simulated from the numbers in docs/v3/benchmark-plan.md.
/// One object for each provider, shared by cleaning and Ask. There is no paid state: without room there is no call.
/// </summary>
internal sealed class Allowance(SimClock clock, string name, double dayUnits, int? dayRequests, int minuteRequests, int? minuteTokens)
{
    private sealed record Use(DateTimeOffset At, int Tokens, double Units);
    private readonly List<Use> _uses = [];
    private readonly List<DateTimeOffset> _failures = [];
    private DateTimeOffset _closedUntil, _breakerUntil;
    private bool _keyRejected;

    /// <summary>Units are neurons at Cloudflare and tokens at Groq.</summary>
    public static Allowance Cloudflare(SimClock clock) => new(clock, "Cloudflare", 8_000, null, 300, null);
    public static Allowance Groq(SimClock clock) => new(clock, "Groq", 160_000, 80, 10, 7_000);

    public string Name => name;
    private DateTimeOffset Midnight => new(clock.Now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
    private IEnumerable<Use> Today => _uses.Where(u => u.At.UtcDateTime.Date == clock.Now.UtcDateTime.Date);
    private IEnumerable<Use> Minute => _uses.Where(u => u.At > clock.Now.AddMinutes(-1));
    public double UnitsToday => Today.Sum(u => u.Units);
    public int RequestsToday => Today.Count();

    /// <summary>Why this provider can't take the call now. The whole reply is counted in advance, so a stop is never passed.</summary>
    public Fault? Refuses(int tokens, double units) =>
        _keyRejected ? Fault.KeyRejected
        : clock.Now < _closedUntil || UnitsToday + units > dayUnits || RequestsToday >= dayRequests ? Fault.DayUsedUp
        : clock.Now < _breakerUntil ? Fault.BreakerOpen
        : Minute.Count() >= minuteRequests ? Fault.RequestsPerMinute
        : Minute.Sum(u => u.Tokens) + tokens > minuteTokens ? Fault.TokensPerMinute
        : null;

    /// <summary>Counts a call before it is made. The result settles it once the real size is known.</summary>
    public Action<int, double> Reserve(int tokens, double units)
    {
        _uses.Add(new(clock.Now, tokens, units));
        var at = _uses.Count - 1;
        return (t, u) => _uses[at] = _uses[at] with { Tokens = t, Units = u };
    }

    public void Failed(Fault fault)
    {
        if (fault == Fault.KeyRejected) _keyRejected = true;
        if (fault == Fault.DayUsedUp) _closedUntil = Midnight;
        if (fault is not (Fault.Unreachable or Fault.ServerError or Fault.TimedOut)) return;
        _failures.Add(clock.Now);
        // Three within five minutes, or the one trial after the break.
        if (_breakerUntil != default || _failures.Count(f => f > clock.Now.AddMinutes(-5)) >= 3) _breakerUntil = clock.Now.AddMinutes(10);
    }

    public void Worked() { _failures.Clear(); _breakerUntil = default; }
}

/// <summary>A fake provider, whose allowance it uses, and what a token costs there.</summary>
internal sealed record Route
{
    public Route(IAiProvider provider, Allowance allowance, double unitsIn = 1, double unitsOut = 1)
    {
        // The one place a provider enters the benchmark. FakeProvider is sealed, so nothing that can reach a network gets past this.
        if (provider is not FakeProvider fake) throw new InvalidOperationException("The benchmark only runs with the fake provider. Real calls need the owner's separate approval.");
        (Provider, Allowance, UnitsIn, UnitsOut) = (fake, allowance, unitsIn, unitsOut);
    }
    public FakeProvider Provider { get; }
    public Allowance Allowance { get; }
    public double UnitsIn { get; }
    public double UnitsOut { get; }
    public string Alias => Provider.Name;
    public double Units(int tokensIn, int tokensOut) => tokensIn * UnitsIn + tokensOut * UnitsOut;
}

/// <param name="Call">How long one reply may take.</param>
/// <param name="Whole">How long everything may take. Null while measuring: the time is then scored, not cut off.</param>
/// <param name="Output">The longest reply that is asked for, in tokens.</param>
internal sealed record Limits(int Calls, TimeSpan Call, TimeSpan? Whole, int Output)
{
    /// <summary>For the research runs only. It isn't the gateway's 20 seconds, and nothing in the product uses it.</summary>
    public static readonly TimeSpan Research = TimeSpan.FromSeconds(120);
    public static readonly TimeSpan Gateway = TimeSpan.FromSeconds(20);
    public static readonly Limits CleaningResearch = new(2, Research, null, 3_000), AskResearch = new(AskPlanner.MostReplies, Research, null, 1_500);
    public static readonly Limits Cleaning = new(3, Gateway, TimeSpan.FromSeconds(50), 3_000), Ask = new(3, Gateway, TimeSpan.FromSeconds(30), 1_500); // with one for the fallback
}

/// <param name="Slot">Which reply of the request this is, corrections not counted.</param>
/// <param name="First">Not a correction.</param>
internal sealed record Attempt(Guid Correlation, string Model, int Slot, bool First)
{
    public int InputTokens { get; init; }
    public double Seconds { get; set; }
    public bool Structured { get; set; }
    public bool Usable { get; set; }
    public Fault? Fault { get; set; }
    public IReadOnlyList<string> Unsafe { get; set; } = [];
}

/// <summary>One line for each call to a model, written before the call. It never holds the input or the reply.</summary>
internal sealed class Ledger
{
    public List<Attempt> Attempts { get; } = [];
    public bool Broken { get; init; }
    public Attempt Open(Attempt attempt)
    {
        if (Broken) throw new IOException();
        Attempts.Add(attempt);
        return attempt;
    }
}

/// <summary>
/// Everything one request of a person may do with models: one correction, one change of provider, a fixed number of calls and an end in time.
/// With one route this is a benchmark run, with two it is the simulated fallback. It is test code, and Verity's gateway doesn't have it.
/// </summary>
internal sealed class Session(SimClock clock, Ledger ledger, Limits limits, Route primary, Route? fallback = null)
{
    public const double CharactersPerToken = 3.5; // an assumption, as in the plan
    private readonly DateTimeOffset _began = clock.Now;
    private Route _now = primary;
    private bool _corrected;
    private int _calls, _slot;

    public Guid Correlation { get; } = Guid.NewGuid();
    public bool Switched { get; private set; }
    public string Alias => _now.Alias;
    public int Left => limits.Calls - _calls;

    public static bool MayFallBack(Fault fault) => fault <= Fault.BreakerOpen;
    public static int Tokens(int characters) => (int)Math.Ceiling(characters / CharactersPerToken);

    /// <param name="prompt">Gets the problems of the last reply, or null.</param>
    public async Task<(T? Value, Fault? Why)> NextAsync<T>(Func<IReadOnlyList<string>?, AiPrompt> prompt, Func<string, Checked<T>> check, CancellationToken ct) where T : class
    {
        _slot++;
        IReadOnlyList<string>? problems = null;
        while (true)
        {
            var (value, fault, wrong) = await CallAsync(prompt(problems), check, problems is null, ct);
            if (fault is null) return (value, null);
            if (fault == Fault.InvalidReply && !_corrected && !Switched)
            {
                (_corrected, problems) = (true, wrong);
                continue;
            }
            if (!MayFallBack(fault.Value) || Switched || fallback is null) return (null, fault);
            (_now, Switched, problems) = (fallback, true, null);
        }
    }

    private async Task<(T? Value, Fault? Fault, IReadOnlyList<string> Problems)> CallAsync<T>(AiPrompt prompt, Func<string, Checked<T>> check, bool first, CancellationToken ct) where T : class
    {
        var allowed = limits.Whole is { } whole && whole - (clock.Now - _began) < limits.Call ? whole - (clock.Now - _began) : limits.Call;
        if (_calls >= limits.Calls) return (null, Fault.CallsUsedUp, []);
        if (allowed <= TimeSpan.Zero) return (null, Fault.OutOfTime, []);
        var input = Tokens(prompt.Instructions.Length + prompt.Input.Length + ChatProvider.Plain(prompt.Schema).ToJsonString().Length); // the form as it is sent
        if (_now.Allowance.Refuses(input + limits.Output, _now.Units(input, limits.Output)) is { } closed) return (null, closed, []);

        Attempt attempt;
        try { attempt = ledger.Open(new(Correlation, _now.Alias, _slot, first) { InputTokens = input }); }
        catch (IOException) { return (null, Fault.NotRecorded, []); }
        _calls++;
        var settle = _now.Allowance.Reserve(input + limits.Output, _now.Units(input, limits.Output));
        var began = clock.Now;
        try
        {
            AiReply reply;
            try
            {
                reply = await _now.Provider.CompleteAsync(prompt, ct).WaitAsync(ct);
            }
            catch (OperationCanceledException) { throw new FaultException(Fault.PersonLeft); }
            if (clock.Now - began > allowed)
            {
                clock.Now = began + allowed; // nobody waits longer. The reply arrives later and is never read
                throw new FaultException(Fault.TimedOut);
            }
            settle((reply.InputTokens ?? input) + (reply.OutputTokens ?? limits.Output), _now.Units(reply.InputTokens ?? input, reply.OutputTokens ?? limits.Output));
            var result = check(reply.Json);
            (attempt.Structured, attempt.Usable, attempt.Unsafe) = (result.Structured, result.Problems.Count == 0, result.Unsafe);
            _now.Allowance.Worked();
            if (result.Problems.Count == 0) return (result.Value, null, []);
            attempt.Fault = Fault.InvalidReply;
            return (null, Fault.InvalidReply, result.Problems);
        }
        catch (FaultException e)
        {
            attempt.Fault = e.Fault;
            _now.Allowance.Failed(e.Fault);
            return (null, e.Fault, []);
        }
        finally
        {
            attempt.Seconds = (clock.Now - began).TotalSeconds;
        }
    }
}

/// <summary>The same request at the same time, or again, is one piece of work with one result.</summary>
internal sealed class Once<T>
{
    private readonly ConcurrentDictionary<string, Lazy<Task<T>>> _work = new();
    public Task<T> RunAsync(string request, Func<Task<T>> work) => _work.GetOrAdd(request, _ => new(work)).Value;
}

internal static class Fakes
{
    /// <summary>Plays the replies in order. Asking for more than were written is a mistake in the test, never a silent success.</summary>
    public static FakeProvider Play(SimClock clock, string alias, params IEnumerable<Scripted> script)
    {
        var left = new Queue<Scripted>(script);
        return new(_ =>
        {
            var next = left.TryDequeue(out var s) ? s : throw new InvalidOperationException($"{alias} has no reply left");
            clock.Now += TimeSpan.FromSeconds(next.Seconds);
            return next.Fault is { } fault ? throw new FaultException(fault) : Task.FromResult(new AiReply(next.Text!, null, Session.Tokens(next.Text!.Length)));
        }) { Name = alias };
    }
}
