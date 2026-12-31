using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests;

/// <summary>The form of a plan that a model is held to, and what a second model may do. Nothing here asks a model.</summary>
public sealed class AskFormTests
{
    private static readonly JsonNode Form = Contract.Schema<Step>();

    /// <summary>As much of JSON Schema as Verity's forms use.</summary>
    private static bool Allows(JsonNode form, JsonNode? value)
    {
        if (form["anyOf"] is JsonArray any) return any.Any(f => Allows(f!, value));
        var kind = value?.GetValueKind() switch { null => "null", JsonValueKind.Object => "object", JsonValueKind.Array => "array", JsonValueKind.String => "string", JsonValueKind.Number => "number", _ => "?" };
        if (!(form["type"] is JsonArray types ? types.Select(t => t!.GetValue<string>()) : [form["type"]!.GetValue<string>()]).Any(t => t == kind || t == "integer" && kind == "number")) return false;
        if (form["enum"] is JsonArray names && !names.Any(n => JsonNode.DeepEquals(n, value))) return false;
        return value switch
        {
            JsonObject o => form["properties"] is JsonObject fields && o.Count == fields.Count && fields.All(f => o.ContainsKey(f.Key) && Allows(f.Value!, o[f.Key])),
            JsonArray a => a.All(i => Allows(form["items"]!, i)),
            _ => true,
        };
    }

    internal static bool Allows(string plan) => Allows(Form, JsonNode.Parse(plan));

    private static JsonNode Written<T>(T value) => JsonSerializer.SerializeToNode(value, Contract.Json)!;
    private static Step Plan(params ToolCall[] calls) => new(3, StepAction.Plan, calls, new(ConclusionKind.Show, ["r1"]), null, []);
    private static ToolCall Run(string id, Metric metric, Dimension[]? by = null, CalculationArgs? sum = null) => new(id, Contract.RunQuery, new(metric, by ?? [], [], [], Order.None), sum);
    private static T?[] OrNone<T>() where T : struct, Enum => [null, .. Enum.GetValues<T>().Select(v => (T?)v)];

    /// <summary>Every measure and every group there can be, 936 and 48 of them: the form has exactly those that the check accepts. So it takes no good plan away.</summary>
    [Fact]
    public void The_form_allows_what_the_check_accepts_and_nothing_else()
    {
        var (good, all) = (0, 0);
        void Same(QueryArgs query)
        {
            var fine = Contract.Problem(query) is null;
            Assert.True(fine == Allows(Form, Written(Plan(new ToolCall("r1", Contract.RunQuery, query, null)))), Written(query).ToJsonString());
            Assert.Equal(fine, Allows(Form, Written(new Step(3, StepAction.Ask, [], null, null, [query]))));
            (good, all) = (good + (fine ? 1 : 0), all + 1);
        }
        foreach (var kind in Enum.GetValues<MetricKind>()) foreach (var of in Enum.GetValues<Entity>()) foreach (var field in OrNone<Field>()) foreach (var per in OrNone<Entity>())
            Same(new(new(kind, of, field, per), [], [], [], Order.None));
        Assert.Equal((21, 936), (good, all)); // counts of 3, average counts of 3, and 5 measures of 3 fields
        // Claims have every field above them, so only the field and its grain decide
        foreach (var field in Enum.GetValues<Field>()) foreach (var grain in OrNone<Grain>()) Same(new(new(MetricKind.Count, Entity.Claims, null, null), [new(field, grain)], [], [], Order.None));
        Assert.Equal((21 + 5 + 4 * 3, 936 + 48), (good, all));
    }

    /// <summary>All of these have the right form. Before 31 December 2026 the first of each pair was shown as an answer, although it is about something else or leaves out a part.</summary>
    [Fact]
    public void A_plan_about_something_the_question_does_not_name_is_refused()
    {
        static ToolCall Q(string id, MetricKind kind, Entity of, Field? field, Field[]? by = null, Entity? per = null, string[]? filters = null) =>
            new(id, Contract.RunQuery, new(new(kind, of, field, per), [.. (by ?? []).Select(f => new Dimension(f, null))], filters ?? [], [], Order.None), null);
        static ToolCall Sum(string id, CalculationKind kind, string left, string? right) => new(id, Contract.Calculate, null, new(kind, left, right));
        static Step Show(string on, params ToolCall[] calls) => new(3, StepAction.Plan, calls, new(ConclusionKind.Show, [on]), null, []);
        var perPolicy = Q("r1", MetricKind.Count, Entity.Claims, null, per: Entity.Policies);
        (string Question, Step Wrong, Step Right)[] cases =
        [
            ("the average claim amount", Show("r1", Q("r1", MetricKind.Total, Entity.Claims, Field.Amount)), Show("r1", Q("r1", MetricKind.Average, Entity.Claims, Field.Amount))), // another way to work it out
            ("the total premium", Show("r1", Q("r1", MetricKind.Count, Entity.Policies, null)), Show("r1", Q("r1", MetricKind.Total, Entity.Policies, Field.Premium))), // a count where a sum was asked for
            ("the total premium", Show("r1", Q("r1", MetricKind.Total, Entity.Claims, Field.Amount)), Show("r1", Q("r1", MetricKind.Total, Entity.Policies, Field.Premium))), // money of another table
            ("claims by region", Show("r1", Q("r1", MetricKind.Count, Entity.Claims, null, [Field.Gender])), Show("r1", Q("r1", MetricKind.Count, Entity.Claims, null, [Field.Region]))),
            ("customers by region and age group", Show("r1", Q("r1", MetricKind.Count, Entity.Customers, null, [Field.Region])), Show("r1", Q("r1", MetricKind.Count, Entity.Customers, null, [Field.Region, Field.AgeGroup]))),
            ("the average number of claims per policy", Show("r1", Q("r1", MetricKind.Count, Entity.Claims, null)), Show("r1", perPolicy)),
            ("the total claim amount as a share of the total premium", Show("r3", Q("r1", MetricKind.Average, Entity.Claims, Field.Amount), Q("r2", MetricKind.Total, Entity.Policies, Field.Premium), Sum("r3", CalculationKind.PercentOf, "r1", "r2")),
                Show("r3", Q("r1", MetricKind.Total, Entity.Claims, Field.Amount), Q("r2", MetricKind.Total, Entity.Policies, Field.Premium), Sum("r3", CalculationKind.PercentOf, "r1", "r2"))),
        ];
        foreach (var (question, wrong, right) in cases)
        {
            var outline = AskAgentTests.Outline(question);
            foreach (var plan in new[] { wrong, right }) Assert.Empty(Contract.Check(JsonSerializer.Serialize(plan, Contract.Json), outline).Problems);
            Assert.True(Contract.Known.Contains(Assert.Single(Contract.Strays(wrong, outline))), question);
            Assert.True(Contract.Strays(right, outline).Count == 0, question);
        }
        Assert.Empty(Contract.Strays(new(3, StepAction.Refuse, [], null, RefusalKind.NotInData, []), AskAgentTests.Outline("claims by region")));
    }

    /// <summary>The mistakes that the first real evaluation found, written here by hand: the form no longer has a place for them, and the check still refuses each one.</summary>
    [Fact]
    public void The_mistakes_of_the_first_evaluation_have_no_place_in_the_form()
    {
        Metric count = new(MetricKind.Count, Entity.Claims, null, null), amount = new(MetricKind.Total, Entity.Claims, Field.Amount, null);
        CalculationArgs sum = new(CalculationKind.PercentOf, "r1", "r1");
        Step[] wrong =
        [
            Plan(Run("r1", new(MetricKind.Average, Entity.Customers, Field.Premium, Entity.Customers))), // E5
            Plan(Run("r1", count with { Field = Field.Amount, Per = Entity.Claims })), // E9
            Plan(Run("r1", count, [new(Field.Region, Grain.Year)])), // E2
            Plan(Run("r1", amount, null, sum)), // M5 and M15: a query and a sum in one call
            Plan(Run("r1", amount with { Per = Entity.Claims })), // M3
            Plan(Run("r1", new(MetricKind.Largest, Entity.Claims, Field.Amount, Entity.Policies), [new(Field.Type, Grain.Year)])), // M10
            Plan(Run("r1", count), new("r2", Contract.Calculate, new(count, [], [], [], Order.None), sum)), // M1
            Plan(Run("r1", amount), new("r2", Contract.Calculate, null, new(CalculationKind.AverageOfGroups, "r1", "r1"))),
            Plan(Run("r1", amount), new("r2", Contract.Calculate, null, new(CalculationKind.Difference, "r1", null))),
            Plan(new ToolCall("r1", "delete_rows", null, null)),
        ];
        var outline = AskOutline.Of(Guid.NewGuid(), "How many claims are there?", new(2026, 12, 24)).Outline!;
        Assert.All(wrong, w => Assert.False(Allows(Form, Written(w))));
        Assert.All(wrong, w => Assert.NotEmpty(Contract.Check(Written(w).ToJsonString(), outline).Problems));
        Assert.True(Allows(Form, Written(Plan(Run("r1", count), new("r2", Contract.Calculate, null, sum)))));
        Assert.True(Allows(Form, Written(new Step(3, StepAction.Refuse, [], null, RefusalKind.Cause, []))));
    }

    /// <summary>Two fake models. The first one ends like this, and the second would answer.</summary>
    private sealed class Two(params AiResult<Conclusion>[] first) : IAiGateway
    {
        public List<bool> Asked { get; } = [];
        public bool IsAvailable(AiPurpose purpose) => true;
        public Task<bool> IsAllowedAsync(Guid user, AiPurpose purpose, CancellationToken ct) => Task.FromResult(true);
        public Task<AiResult<T>> AskAsync<T>(Guid user, AiRequest request, CancellationToken ct) where T : class
        {
            Asked.Add(request.Second);
            return Task.FromResult((AiResult<T>)(object)(request.Second ? new(new Conclusion(ConclusionKind.Show, ["r1"]), null, Guid.NewGuid()) : first[Math.Min(Asked.Count, first.Length) - 1]));
        }
    }

    /// <summary>The proposed contract: which end of the first model lets the second one be asked. "1+1" is one call to each. The last column is what the code does today, which only differs after a bad reply.</summary>
    [Theory]
    [InlineData(AiFailure.TimedOut, null, "1+1", "1+1")]
    [InlineData(AiFailure.NoRoom, AiFault.UsedUp, "1+1", "1+1")]
    [InlineData(AiFailure.NoRoom, AiFault.Paused, "1+1", "1+1")]
    [InlineData(AiFailure.ProviderFailed, AiFault.Unreachable, "1+1", "1+1")]
    [InlineData(AiFailure.ProviderFailed, AiFault.ServerError, "1+1", "1+1")]
    [InlineData(AiFailure.ProviderFailed, AiFault.Busy, "1+1", "1+1")]
    [InlineData(AiFailure.ProviderFailed, AiFault.RateLimited, "1+1", "1+1")]
    [InlineData(AiFailure.ProviderFailed, AiFault.KeyRejected, "1+0", "1+0")]
    [InlineData(AiFailure.ProviderFailed, AiFault.Refused, "1+0", "1+0")]
    [InlineData(AiFailure.ProviderFailed, AiFault.Rejected, "1+0", "1+0")]
    [InlineData(AiFailure.NoPermission, null, "1+0", "1+0")]
    [InlineData(AiFailure.LimitReached, null, "1+0", "1+0")]
    [InlineData(AiFailure.NotCleared, null, "1+0", "1+0")]
    [InlineData(AiFailure.TooLarge, null, "1+0", "1+0")]
    [InlineData(AiFailure.Internal, null, "1+0", "1+0")]
    [InlineData(AiFailure.InvalidResponse, null, "2+0", "2+1")] // one correction, and then the end
    public async Task A_second_model_stands_in_for_a_provider_and_not_for_a_wrong_answer(AiFailure failure, AiFault? fault, string proposed, string today)
    {
        async Task<string> CallsAsync(bool? secondAfterBadReply, IReadOnlyList<string> problems, params AiResult<Conclusion>[] first)
        {
            var ai = new Two(first);
            AiRequest Ask(IReadOnlyList<string>? _) => new(AiPurpose.Ask, null, Guid.Empty, null!);
            Func<Conclusion, IReadOnlyList<string>> check = _ => ai.Asked.Last() ? [] : problems;
            var talked = await (secondAfterBadReply is { } given ? ai.TalkAsync(Guid.NewGuid(), Ask, TimeSpan.FromMinutes(1), "no form", check, NullLogger.Instance, TestContext.Current.CancellationToken, given)
                : ai.TalkAsync(Guid.NewGuid(), Ask, TimeSpan.FromMinutes(1), "no form", check, NullLogger.Instance, TestContext.Current.CancellationToken));
            Assert.Equal(ai.Asked.Last(), talked.Value is not null);
            return $"{ai.Asked.Count(s => !s)}+{ai.Asked.Count(s => s)}";
        }
        AiResult<Conclusion> end = new(null, failure, Guid.NewGuid(), fault);
        Assert.Equal((proposed, today), (await CallsAsync(false, [], end), await CallsAsync(null, [], end)));
        // A reply in the right form that breaks a rule counts as a bad one, also after a correction
        if (failure != AiFailure.InvalidResponse) return;
        AiResult<Conclusion> plan = new(new(ConclusionKind.Show, []), null, Guid.NewGuid());
        Assert.Equal((proposed, today), (await CallsAsync(false, ["a rule"], plan), await CallsAsync(null, ["a rule"], plan)));
    }
}
