using System.Diagnostics;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application;

/// <param name="Value">A reply that passed every check. Null: there is none, and <c>Failure</c> says why.</param>
/// <param name="Asked">A call to a model began, whatever came of it.</param>
internal sealed record Talked<T>(T? Value, Guid? Call, bool Asked, AiFailure? Failure) where T : class;

/// <summary>
/// Everything one request of a person may do with models, the same for all three uses: one call, one correction, and one change to the second model, which gets no correction. So 3 calls at most, and nobody goes back.
/// </summary>
internal static class AiTalk
{
    /// <summary>With less time than this, no further call begins.</summary>
    public static readonly TimeSpan Least = TimeSpan.FromSeconds(8);
    /// <summary>For a request about a batch, which may last 50 seconds.</summary>
    public static readonly TimeSpan Batch = TimeSpan.FromSeconds(48);

    /// <param name="ask">The request, and with problems its correction. The second model gets exactly the first request, and nothing about what the first one said.</param>
    /// <param name="check">What is wrong with a reply, in Verity's own words. Nothing: it can be used.</param>
    /// <param name="secondAfterBadReply">False is the proposed contract in docs/v3/architecture.md: a second model stands in for a provider that can't answer, not for a model that answered wrongly. Nobody passes it until the owner decides.</param>
    /// <param name="correct">False: a wrong reply isn't sent back. A prompt that says nothing about corrections was never tried with one.</param>
    public static async Task<Talked<T>> TalkAsync<T>(this IAiGateway ai, Guid user, Func<IReadOnlyList<string>?, AiRequest> ask, TimeSpan whole, string noStructure,
        Func<T, IReadOnlyList<string>> check, ILogger log, CancellationToken ct, bool secondAfterBadReply = true, bool correct = true) where T : class
    {
        var watch = Stopwatch.StartNew();
        var first = ask(null);
        var (request, asked, corrected) = (first, false, false);
        Talked<T>? last = null;
        while (true)
        {
            var result = await ai.AskAsync<T>(user, request with { Left = whole - watch.Elapsed }, ct);
            if (last is not null && result.CallId is null) return last; // nobody was asked this time, so what happened before stays
            asked |= result.CallId is not null;
            var failure = result.Failure;
            IReadOnlyList<string> problems = [];
            if (failure is null or AiFailure.InvalidResponse)
            {
                problems = result.Value is { } value ? check(value) : [noStructure];
                if (problems.Count == 0) return new(result.Value, result.CallId, asked, null);
                failure = AiFailure.InvalidResponse;
                log.LogWarning("A reply for {Purpose} {Id} was refused: {Problems}", first.Purpose, first.CorrelationId, string.Join("; ", problems));
            }
            last = new(null, null, asked, failure);
            if (request.Second || whole - watch.Elapsed < Least) return last;
            if (failure == AiFailure.InvalidResponse && correct && !corrected) (request, corrected) = (ask(problems), true);
            else if (failure == AiFailure.InvalidResponse && secondAfterBadReply || failure is AiFailure.TimedOut or AiFailure.NoRoom || failure == AiFailure.ProviderFailed && result.Fault is not (AiFault.KeyRejected or AiFault.Refused or AiFault.Rejected)) request = first with { Second = true };
            else return last;
        }
    }
}
