using Verity.Api.Application;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests;

internal static class Inputs
{
    /// <summary>What the product can't do: input for the gateway from any text. By its private constructor, so that only a test gets there.</summary>
    public static AiInput Raw(string text, AiPurpose purpose = AiPurpose.Ask, bool cleared = true, Guid? owner = null) =>
        (AiInput)Activator.CreateInstance(typeof(AiInput), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, [purpose, text, cleared, owner], null)!;
}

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
