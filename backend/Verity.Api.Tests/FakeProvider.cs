using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests;

internal static class Inputs
{
    /// <summary>What the product can't do: input for the gateway from any text. By its private constructor, so that only a test gets there.</summary>
    public static AiInput Raw(string text, AiPurpose purpose = AiPurpose.Ask, bool cleared = true, Guid? owner = null) =>
        (AiInput)Activator.CreateInstance(typeof(AiInput), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, [purpose, text, cleared, owner, null], null)!;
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
        services.AddSingleton<IAiGateway>(p => ActivatorUtilities.CreateInstance<AiGateway>(p).SayingYes(p.GetServices<AiRoute>()));
    }

    /// <summary>Asks with the prompts and forms from before Columns and Recipe. A whole plan or reply can say far more than the smaller forms, so this is how the checks behind both are attacked.</summary>
    public static void UseOldForms(this IServiceCollection services)
    {
        services.AddSingleton(p => new AskPlanner(p.GetRequiredService<IAiGateway>(), p.GetRequiredService<TimeProvider>(), p.GetRequiredService<ILogger<AskPlanner>>()) { OldForm = true });
        services.AddSingleton(p => new SuggestionService(p.GetRequiredService<TenantDb>(), p.GetRequiredService<IAiGateway>(), p.GetRequiredService<ILogger<SuggestionService>>()) { OldForm = true });
    }

    public static AiRoute[] Routes(IAiProvider first, IAiProvider? second = null) =>
        [.. Enum.GetValues<AiPurpose>().Select(p => new AiRoute(p, Model(first), second is null ? null : Model(second)))];
    private static AiModel Model(IAiProvider provider) => new(provider, new($"t{Guid.NewGuid():N}"[..20], new("tests", 1e9, 1_000_000), TimeProvider.System), 3_000); // an account of its own, so no test pauses another one
}

/// <summary>For all tests about something else: the person said yes to every model, just before they ask. AiPermissionTests uses the gateway without this.</summary>
internal static class Yes
{
    public static IAiGateway SayingYes(this AiGateway gateway, IEnumerable<AiRoute> routes) => new Permitting(gateway, [.. routes]);

    public static async Task SayAsync(Guid user, params IEnumerable<(AiPurpose Purpose, string Provider, string Model)> models)
    {
        if (user == Guid.Empty) return;
        foreach (var (purpose, provider, model) in models)
            try { await ApiFixture.ScalarAsync<int>(
                """
                with n as (insert into app.ai_notices (id, purpose, provider, model, body) values (md5($1 || $2 || $3), $1, $2, $3, 'A text for tests.') on conflict do nothing),
                     p as (insert into app.ai_permissions (owner_id, notice_id) values ($4, md5($1 || $2 || $3)) on conflict do nothing) select 1
                """, DataSummary.Named(purpose), provider, model, user); }
            catch (Npgsql.PostgresException e) when (e.SqlState is "23514" or "22021") { } // a malformed name, which nobody can allow
    }

    private sealed class Permitting(AiGateway gateway, AiRoute[] routes) : IAiGateway
    {
        private Task SayAsync(Guid user, AiPurpose purpose) => Yes.SayAsync(user, routes.Where(r => r.Purpose == purpose).SelectMany(r => new[] { r.First, r.Second }.OfType<AiModel>()).Select(m => (purpose, m.Provider.Name, m.Provider.Model)));
        public bool IsAvailable(AiPurpose purpose) => gateway.IsAvailable(purpose);
        public async Task<bool> IsAllowedAsync(Guid user, AiPurpose purpose, CancellationToken ct) { await SayAsync(user, purpose); return await gateway.IsAllowedAsync(user, purpose, ct); }
        public async Task<AiResult<T>> AskAsync<T>(Guid user, AiRequest request, CancellationToken ct) where T : class { await SayAsync(user, request.Purpose); return await gateway.AskAsync<T>(user, request, ct); }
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
