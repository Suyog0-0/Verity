using Verity.Api.Infrastructure;

namespace Verity.Api.Tests;

/// <summary>Answers what it is told to, always the same.</summary>
internal sealed class FakeProvider(Func<CancellationToken, Task<AiReply>> answer) : IAiProvider
{
    public FakeProvider(string json) : this(_ => Task.FromResult(new AiReply(json, 12, 34))) { }
    public string Name { get; init; } = "fake";
    public string Model { get; init; } = "fake-1";
    public int Calls;
    public AiPrompt? Last;
    public Task<AiReply> CompleteAsync(AiPrompt prompt, CancellationToken ct)
    {
        Interlocked.Increment(ref Calls);
        Last = prompt;
        return answer(ct);
    }
}
