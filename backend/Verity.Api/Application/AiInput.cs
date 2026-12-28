using Verity.Api.Application.Agent;

namespace Verity.Api.Application;

/// <summary>
/// The only kind of data the gateway takes. It can't be made from a text, only from something that was filtered, so there is no way around the filter,
/// for the first provider or for one that stands in. Cleaning is filtered by <see cref="DataSummary"/>, explanations are made only of <see cref="Explanations"/>, Ask sends only an <see cref="AskOutline"/>, which has no result in it.
/// </summary>
public sealed class AiInput
{
    private AiInput(AiPurpose purpose, string text, bool cleared, Guid? owner = null) => (Purpose, Text, Cleared, Owner) = (purpose, text, cleared, owner);

    public AiPurpose Purpose { get; }
    public string Text { get; }
    /// <summary>False: the second look found something that Verity didn't write. The gateway then asks nobody.</summary>
    public bool Cleared { get; }
    /// <summary>Ask: whose question it is. Cleaning has a batch in its place, and the database checks whose that is.</summary>
    public Guid? Owner { get; }

    /// <param name="problems">Verity's own words about an earlier reply.</param>
    public static AiInput Of(DataSummary summary, IReadOnlyList<string>? problems = null)
    {
        var text = summary.Input(problems);
        return new(AiPurpose.CleaningPlan, text, DataSummary.IsClear(text));
    }

    public static AiInput Of(Explanations about, IReadOnlyList<string>? problems = null)
    {
        var text = about.Input(problems);
        return new(AiPurpose.Explanation, text, Explanations.IsClear(text));
    }

    public static AiInput Of(AskOutline outline, int left, IReadOnlyList<string>? problems = null)
    {
        var text = outline.Input(left, problems);
        return new(AiPurpose.Ask, text, AskOutline.IsClear(text), outline.User);
    }
}
