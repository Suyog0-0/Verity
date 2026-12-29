using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Verity.Api.Application;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests;

internal static class Inputs
{
    /// <summary>What the product can't do: input for the gateway from any text. By its private constructor, so that only a test gets there.</summary>
    public static AiInput Raw(string text, AiPurpose purpose = AiPurpose.Ask, bool cleared = true, Guid? owner = null) =>
        (AiInput)Activator.CreateInstance(typeof(AiInput), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, [purpose, text, cleared, owner], null)!;
}

/// <summary>The switches and routes that the running API doesn't have.</summary>
internal static class TestAi
{
    public static IWebHostBuilder UseAi(this IWebHostBuilder b, string enabled = "true")
    {
        foreach (var name in (string[])["AI_CLEANING_ENABLED", "AI_ASK_ENABLED", "AI_EXPLANATIONS_ENABLED"]) b.UseSetting(name, enabled);
        return b;
    }

    /// <summary>One model for every purpose, and perhaps a second one. Explanations are among them only here.</summary>
    public static void AddAi(this IServiceCollection services, IAiProvider first, IAiProvider? second = null)
    {
        foreach (var route in Routes(first, second)) services.AddSingleton(route);
    }

    public static AiRoute[] Routes(IAiProvider first, IAiProvider? second = null) =>
        [.. Enum.GetValues<AiPurpose>().Select(p => new AiRoute(p, Model(first), second is null ? null : Model(second)))];
    private static AiModel Model(IAiProvider provider) => new(provider, new(provider.Name, new("tests", 1e9, 1_000_000), new Hurried()), 3_000);

    /// <summary>Six minutes pass between two looks, so failures never add up to a pause. ProviderTests is about those.</summary>
    private sealed class Hurried : TimeProvider
    {
        private long _looks;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddMinutes(6 * Interlocked.Increment(ref _looks));
    }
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
