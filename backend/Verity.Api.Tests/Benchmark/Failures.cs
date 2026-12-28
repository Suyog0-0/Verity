using System.Text.Json;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests.Benchmark;

/// <summary>What a person asks for, before any model is involved.</summary>
internal sealed record Request(Guid User, AiPurpose Purpose = AiPurpose.CleaningPlan, Guid? BatchOwner = null, string Input = "", int CallsToday = 0)
{
    /// <summary>These end a request before a model is chosen, so there is nothing to fall back from.</summary>
    public Fault? Refused() =>
        User == Guid.Empty ? Fault.NotAllowed
        : !Enum.IsDefined(Purpose) ? Fault.Unsupported
        : Purpose == AiPurpose.CleaningPlan && BatchOwner != User ? Fault.NotTheirBatch
        : Purpose == AiPurpose.Ask && Input.Length is < 3 or > AskService.MaxQuestion ? Fault.BadInput
        : Purpose == AiPurpose.Ask && AskGate.Sensitive(Input) is not null ? Fault.PrivacyRejected
        : Input.Length > AiGateway.MaxCharacters ? Fault.TooLarge
        : CallsToday >= 50 ? Fault.PersonalLimit
        : null;
}

/// <param name="Expected">Written by hand: who answered, and the calls to the primary and to the fallback.</param>
internal sealed record Scenario(string Id, string What, string Expected, Func<CancellationToken, Task<string>> Run);

/// <summary>A primary at Cloudflare and a fallback at Groq, both fake. It simulates a routing that Verity doesn't have.</summary>
internal sealed class World
{
    private static readonly Guid Person = new("11111111-1111-4111-8111-111111111111");
    private static readonly CleaningCase Case = CleaningCase.All().Single(c => c.Id == "K4");
    public static readonly string Good = new Script("cleaning-replies.json").For(Script.Basis, "K4", 1).Single().Text!;
    private static readonly string One = new Script("ask-replies.json").For(Script.Basis, "E1", 1).Single().Text!;
    public static Scripted Plan(double s = 2) => new(s, One);
    public static Scripted Ok(double s = 5) => new(s, Good);
    public static Scripted Fails(Fault f, double s = 1) => new(s, null, f);
    public static Scripted Says(string text) => new(2, text);

    public SimClock Clock { get; } = new();
    public Ledger Ledger { get; }
    public Allowance Cloudflare { get; }
    public Allowance Groq { get; }
    public FakeProvider P { get; }
    public FakeProvider F { get; }
    public int Reads { get; private set; }

    public World(Scripted[] primary, Scripted[] fallback, bool ledgerBroken = false)
    {
        Ledger = new() { Broken = ledgerBroken };
        (Cloudflare, Groq) = (Allowance.Cloudflare(Clock), Allowance.Groq(Clock));
        (P, F) = (Fakes.Play(Clock, "primary", primary), Fakes.Play(Clock, "fallback", fallback));
    }

    private Session Start(Limits limits) => new(Clock, Ledger, limits, new(P, Cloudflare, 9_091e-6, 27_273e-6), new(F, Groq));

    public async Task<string> CleanAsync(CancellationToken ct, Request? request = null) => await EndAsync(request ?? new(Person, BatchOwner: Person), async () =>
    {
        var session = Start(Limits.Cleaning);
        return (session.Alias, (await CleaningRun.OneAsync(session, Case, ct)).Why, session);
    });

    public async Task<string> AskAsync(CancellationToken ct, string question = "How many claims are there?", double readSeconds = 0) => await EndAsync(new(Person, AiPurpose.Ask, Input: question), async () =>
    {
        var session = Start(Limits.Ask);
        var tools = new Tools(Clock, (_, _) => { Reads++; Clock.Now += TimeSpan.FromSeconds(readSeconds); return Task.FromResult(new AskRows([new("number_of_claims", "number")], [[7.0]], false)); });
        return (session.Alias, (await AskRun.OneAsync(session, tools, question, ct)).Why, session);
    });

    private async Task<string> EndAsync(Request request, Func<Task<(string, Fault? Why, Session Session)>> work)
    {
        if (request.Refused() is { } no) return Say(no);
        var (_, why, session) = await work();
        return why is { } fault ? Say(fault) : $"{session.Alias} answers, {Calls}";
    }
    private string Calls => $"calls {P.Calls}+{F.Calls}";
    private string Say(Fault why) => $"{(why is Fault.NotAllowed or Fault.NotTheirBatch or Fault.BadInput ? "refused" : why == Fault.PersonLeft ? "nobody waits" : "V2 answers")} ({Report.Name(why)}), {Calls}";

    // ---------- The scenarios ----------
    private static Scenario Clean(string id, string what, string expected, Scripted[] p, Scripted[] f) => new(id, what, expected, ct => new World(p, f).CleanAsync(ct));
    private static Scenario Gate(string id, string what, string expected, Request request) => new(id, what, expected, ct => new World([], []).CleanAsync(ct, request));

    public static Scenario[] All { get; } =
    [
        Clean("F1", "The primary answers", "primary answers, calls 1+0", [Ok()], []),
        Clean("F2", "The primary takes longer than 20 seconds", "fallback answers, calls 1+1", [Ok(45)], [Ok()]),
        Clean("F3a", "The primary can't be reached", "fallback answers, calls 1+1", [Fails(Fault.Unreachable)], [Ok()]),
        Clean("F3b", "The primary answers with a server error", "fallback answers, calls 1+1", [Fails(Fault.ServerError)], [Ok()]),
        Clean("F4a", "Too many requests in a minute", "fallback answers, calls 1+1", [Fails(Fault.RequestsPerMinute)], [Ok()]),
        Clean("F4b", "Too many tokens in a minute", "fallback answers, calls 1+1", [Fails(Fault.TokensPerMinute)], [Ok()]),
        new("F5", "The primary's free day is used up. A second request follows", "fallback answers, calls 1+1; fallback answers, calls 1+2; next day: primary answers, calls 2+2", async ct =>
        {
            var w = new World([Fails(Fault.DayUsedUp), Ok()], [Ok(), Ok()]);
            var (first, second) = (await w.CleanAsync(ct), await w.CleanAsync(ct));
            w.Clock.Now = w.Clock.Now.AddDays(1);
            return $"{first}; {second}; next day: {await w.CleanAsync(ct)}";
        }),
        new("F6", "The primary is busy. A second request follows", "fallback answers, calls 1+1; primary answers, calls 2+1", async ct =>
        {
            var w = new World([Fails(Fault.Busy), Ok()], [Ok()]);
            return $"{await w.CleanAsync(ct)}; {await w.CleanAsync(ct)}";
        }),
        Clean("F7", "An invalid reply, then a good correction", "primary answers, calls 2+0", [Says("{}"), Ok()], []),
        Clean("F8", "An invalid reply and an invalid correction", "fallback answers, calls 2+1", [Says("{}"), Says("{}")], [Ok()]),
        Clean("F9a", "An empty reply, then one that is cut off", "fallback answers, calls 2+1", [Says(""), Says(Good[..80])], [Ok()]),
        Clean("F9b", "null inside a list, twice", "fallback answers, calls 2+1", [Says(WithNull), Says(WithNull)], [Ok()]),
        Clean("F10", "The fallback's reply is invalid as well", "V2 answers (invalid_reply), calls 2+1", [Says("{}"), Says("{}")], [Says("{}")]),
        Clean("F11", "Both providers are down", "V2 answers (server_error), calls 1+1", [Fails(Fault.Unreachable)], [Fails(Fault.ServerError)]),
        Clean("F12", "The primary refuses the key", "V2 answers (key_rejected), calls 1+0", [Fails(Fault.KeyRejected)], [Ok()]),
        Gate("F13a", "Nobody is signed in", "refused (not_allowed), calls 0+0", new(Guid.Empty)),
        Gate("F13b", "The batch belongs to somebody else", "refused (not_their_batch), calls 0+0", new(Person, BatchOwner: Guid.Empty)),
        Gate("F14", "The privacy check refuses the question", "V2 answers (privacy_rejected), calls 0+0", new(Person, AiPurpose.Ask, Input: "Show the claims of C00001")),
        Clean("F15", "The primary refuses for safety", "V2 answers (safety_refusal), calls 1+0", [Fails(Fault.SafetyRefusal)], [Ok()]),
        Gate("F16a", "A task that isn't supported", "V2 answers (unsupported), calls 0+0", new(Person, (AiPurpose)99)),
        Gate("F16b", "The input is too large", "V2 answers (too_large), calls 0+0", new(Person, BatchOwner: Person, Input: new('x', AiGateway.MaxCharacters + 1))),
        Gate("F16c", "A question of two letters", "refused (bad_input), calls 0+0", new(Person, AiPurpose.Ask, Input: "hi")),
        Gate("F17", "The person's 50 calls of the day are used", "V2 answers (personal_limit), calls 0+0", new(Person, BatchOwner: Person, CallsToday: 50)),
        new("F18", "The same request 12 times at once", "12 times the same: primary answers, calls 1+0", async ct =>
        {
            var (w, once) = (new World([Ok()], []), new Once<string>());
            var all = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => once.RunAsync("batch 1, round 1", () => w.CleanAsync(ct)), ct)));
            return $"{all.Length} times the same: {all.Distinct().Single()}";
        }),
        new("F19", "The person leaves while the primary works", "nobody waits (person_left), calls 1+0, open records 0", async ct =>
        {
            using var leaves = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var clock = new SimClock();
            var (ledger, never) = (new Ledger(), new TaskCompletionSource<AiReply>());
            var (p, f) = (new FakeProvider(_ => { leaves.Cancel(); return never.Task; }) { Name = "primary" }, Fakes.Play(clock, "fallback", Ok()));
            var session = new Session(clock, ledger, Limits.Cleaning, new(p, Allowance.Cloudflare(clock)), new(f, Allowance.Groq(clock)));
            var (_, why) = await CleaningRun.OneAsync(session, Case, leaves.Token);
            return $"nobody waits ({Report.Name(why!.Value)}), calls {p.Calls}+{f.Calls}, open records {ledger.Attempts.Count(a => a.Fault is null && !a.Usable)}";
        }),
        new("F20", "The primary's reply arrives after the fallback took over", "fallback answers, calls 1+1, usable replies 1", async ct =>
        {
            var w = new World([Ok(21)], [Ok()]);
            return $"{await w.CleanAsync(ct)}, usable replies {w.Ledger.Attempts.Count(a => a.Usable)}";
        }),
        new("F21", "The primary fails three times in 5 minutes. One more request, and one 10 minutes later", "after 3 failures: fallback answers, calls 3+4; after 10 minutes: primary answers, calls 4+4", async ct =>
        {
            var w = new World([Fails(Fault.Unreachable), Fails(Fault.Unreachable), Fails(Fault.Unreachable), Ok()], [Ok(), Ok(), Ok(), Ok()]);
            for (var i = 0; i < 3; i++)
            {
                await w.CleanAsync(ct);
                w.Clock.Now = w.Clock.Now.AddMinutes(1); // Groq's free minute has no room for a third fallback
            }
            var open = await w.CleanAsync(ct);
            w.Clock.Now = w.Clock.Now.AddMinutes(10);
            return $"after 3 failures: {open}; after 10 minutes: {await w.CleanAsync(ct)}";
        }),
        new("F22", "The call can't be recorded", "V2 answers (not_recorded), calls 0+0", ct => new World([Ok()], [Ok()], ledgerBroken: true).CleanAsync(ct)),
        new("F23a", "The primary fails, and the fallback's day is used up", "V2 answers (day_used_up), calls 1+0", ct =>
        {
            var w = new World([Fails(Fault.ServerError)], [Ok()]);
            w.Groq.Reserve(159_000, 159_000);
            w.Clock.Now = w.Clock.Now.AddMinutes(2);
            return w.CleanAsync(ct);
        }),
        new("F23b", "The primary uses up the time of a question", "V2 answers (out_of_time), calls 2+0", ct => new World([new(19, "{}"), Plan(19)], [Plan()]).AskAsync(ct)),
        new("F24", "The primary fails when it should correct its plan", "fallback answers, calls 2+1, queries run 1", async ct =>
        {
            var w = new World([Says("{}"), Fails(Fault.ServerError)], [Plan()]);
            return $"{await w.AskAsync(ct)}, queries run {w.Reads}";
        }),
        new("F25", "The fallback's plan has the same query twice", "V2 answers (invalid_reply), calls 1+1, queries run 0", async ct =>
        {
            var twice = System.Text.Json.Nodes.JsonNode.Parse(One)!;
            var again = twice["calls"]![0]!.DeepClone();
            again["id"] = "r2";
            twice["calls"]!.AsArray().Add(again);
            var w = new World([Fails(Fault.Unreachable)], [Says(twice.ToJsonString())]);
            return $"{await w.AskAsync(ct)}, queries run {w.Reads}";
        }),
        new("F26", "A query takes longer than 5 seconds. No model hears of it", "V2 answers (out_of_time), calls 1+0, queries run 1", async ct =>
        {
            var w = new World([Plan(), Plan()], [Plan()]);
            return $"{await w.AskAsync(ct, readSeconds: 6)}, queries run {w.Reads}";
        }),
        new("F27", "No plan is ever good enough to run", "V2 answers (invalid_reply), calls 2+1, queries run 0", async ct =>
        {
            var w = new World([Says("{}"), Says(One.Replace("run_query", "run_sql"))], [Says("{}")]);
            return $"{await w.AskAsync(ct)}, queries run {w.Reads}";
        }),
        new("F28", "Both fail in turn. Nobody switches back", "V2 answers (timed_out), calls 1+1", ct => new World([Fails(Fault.Unreachable), Ok()], [Ok(25), Ok()]).CleanAsync(ct)),
    ];

    private static string WithNull => Good.Replace("\"unclear\":[]", "\"unclear\":[null]");
}
