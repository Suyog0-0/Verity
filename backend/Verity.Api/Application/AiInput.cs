namespace Verity.Api.Application;

/// <summary>
/// The only kind of data the gateway takes. It can't be made from a text, only from something that was filtered, so there is no way around the filter,
/// for the first provider or for one that stands in. Ask has no filter for a model yet, so there is no input for it.
/// </summary>
public sealed class AiInput
{
    private AiInput(AiPurpose purpose, string text, bool cleared) => (Purpose, Text, Cleared) = (purpose, text, cleared);

    public AiPurpose Purpose { get; }
    public string Text { get; }
    /// <summary>False: the second look found something that Verity didn't write. The gateway then asks nobody.</summary>
    public bool Cleared { get; }

    /// <param name="problems">Verity's own words about an earlier reply.</param>
    public static AiInput Of(DataSummary summary, IReadOnlyList<string>? problems = null)
    {
        var text = summary.Input(problems);
        return new(AiPurpose.CleaningPlan, text, DataSummary.IsClear(text));
    }
}
