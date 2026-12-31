using System.Text;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application;

/// <param name="Quota">Shared by every model of the same provider.</param>
/// <param name="MaxOutput">The longest reply, in tokens, reasoning included.</param>
/// <param name="UnitsIn">What one token costs in the units of the quota.</param>
public sealed record AiModel(IAiProvider Provider, AiQuota Quota, int MaxOutput, double UnitsIn = 1, double UnitsOut = 1)
{
    private const double CharactersPerToken = 3.5; // an assumption. A reply says the real size
    private const int Added = 500; // also an assumption: what a provider puts around a prompt by itself
    public static int Tokens(int characters) => (int)Math.Ceiling(characters / CharactersPerToken);
    /// <summary>A token stands for one byte or more, so a text can't have more tokens than bytes.</summary>
    public static int Most(string text) => Encoding.UTF8.GetByteCount(text) + Added;
    public double Units(int tokensIn, int tokensOut) => tokensIn * UnitsIn + tokensOut * UnitsOut;
}

/// <summary>Which model answers for a purpose, and which one is asked once if the first can't.</summary>
public sealed record AiRoute(AiPurpose Purpose, AiModel First, AiModel? Second = null);

/// <summary>
/// The only models Verity can use. They stand here and not in a setting, so no setting brings in another one, least of all a paid one. They are candidates for a test and not approved: docs/v3/benchmark-plan.md.
/// NOBODY CALLS THIS in the running API, so it has no route and every AI feature stays off. The tests call it with a stand-in on this computer, and the pilot (PilotRun.cs) with one model alone.
/// Explanations have no entry on purpose: Verity writes them itself.
/// </summary>
public static class AiRoutes
{
    public const string Gemma = "@cf/google/gemma-4-26b-a4b-it", Glm = "@cf/zai-org/glm-4.7-flash", GptOss = "openai/gpt-oss-120b";

    /// <param name="key">For Cloudflare only.</param>
    /// <param name="groqKey">For Groq only.</param>
    public static AiRoute[] Candidates(IConfiguration config, TimeProvider clock, Uri cloudflare, Uri groq, HttpMessageHandler? transport = null, string? key = null, string? groqKey = null)
    {
        AiQuota first = new("cloudflare", AiLimits.Cloudflare(config), clock), second = new("groq", AiLimits.Groq(config), clock);
        var gptOss = new GroqProvider(GptOss, groq, transport, groqKey);
        // Neurons for a token: Cloudflare's prices, read on 29 December 2026
        return
        [
            new(AiPurpose.CleaningPlan, new(new CloudflareProvider(Gemma, cloudflare, transport, key), first, 3_000, 9_091e-6, 27_273e-6), new(gptOss, second, 3_000)),
            new(AiPurpose.Ask, new(new CloudflareProvider(Glm, cloudflare, transport, key), first, 1_500, 5_500e-6, 36_400e-6), new(gptOss, second, 1_500)),
        ];
    }
}
