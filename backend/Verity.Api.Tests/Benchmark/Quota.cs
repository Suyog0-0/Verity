namespace Verity.Api.Tests.Benchmark;

/// <summary>
/// Plays the planned calls against the free limits, on the simulated clock. Sizes going in are measured from the prompts and turned into tokens
/// with an assumed 3.5 characters each. Sizes coming back are assumed. So this is an estimate of the real run, and no provider was asked.
/// </summary>
internal static class Quota
{
    public const int CleaningOut = 2_000, AskOut = 800; // assumed
    public sealed record Plan(string Test, int[] InputTokens, int Out, int Most, double UnitsIn, double UnitsOut);
    public sealed record Day(string Provider, int Number, int Calls, double Units);
    public sealed record Need(string Provider, string Test, int Calls, int TokensIn, int TokensOut, double Units);

    /// <summary>Neurons for a token: the prices of 27 December 2026, for a million tokens in and out.</summary>
    public static Plan[] Cloudflare(int[] cleaning, int[] ask) =>
        [new("Cleaning, Gemma 4 26B", cleaning, CleaningOut, Limits.CleaningResearch.Output, 9_091e-6, 27_273e-6), new("Ask, GLM-4.7-Flash", ask, AskOut, Limits.AskResearch.Output, 5_500e-6, 36_400e-6)];
    public static Plan[] Groq(int[] cleaning, int[] ask) =>
        [new("Cleaning, GPT-OSS 120B", cleaning, CleaningOut, Limits.CleaningResearch.Output, 1, 1), new("Ask, GPT-OSS 120B", ask, AskOut, Limits.AskResearch.Output, 1, 1)];

    public static Need Of(string provider, Plan p) => new(provider, p.Test, p.InputTokens.Length, p.InputTokens.Sum(), p.InputTokens.Length * p.Out, p.InputTokens.Sum() * p.UnitsIn + p.InputTokens.Length * p.Out * p.UnitsOut);

    /// <summary>A stop never fails a call: the call waits for the next minute or the next day.</summary>
    public static List<Day> Play(Func<SimClock, Allowance> provider, params IEnumerable<Plan> plans)
    {
        var clock = new SimClock { Now = new(2026, 12, 24, 0, 0, 0, TimeSpan.Zero) };
        var (allowance, days, day) = (provider(clock), new List<Day>(), 1);
        void Close() => days.Add(new(allowance.Name, day, allowance.RequestsToday, allowance.UnitsToday));
        foreach (var plan in plans)
        foreach (var tokens in plan.InputTokens)
        {
            double Units(int o) => tokens * plan.UnitsIn + o * plan.UnitsOut;
            while (allowance.Refuses(tokens + plan.Most, Units(plan.Most)) is { } why)
            {
                if (why == Fault.DayUsedUp)
                {
                    if (allowance.RequestsToday == 0) throw new InvalidOperationException("One call is larger than a whole day");
                    Close();
                    day++;
                    clock.Now = new(clock.Now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
                }
                else clock.Now += TimeSpan.FromSeconds(1);
            }
            allowance.Reserve(tokens + plan.Most, Units(plan.Most))(tokens + plan.Out, Units(plan.Out));
            clock.Now += TimeSpan.FromSeconds(5);
        }
        Close();
        return days;
    }
}
