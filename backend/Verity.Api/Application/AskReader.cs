using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Verity.Api.Application;

/// <summary>What Verity made of a question: a query, or a message with up to four queries to choose from instead.</summary>
/// <param name="Why">If there is no query: what kind of reason there is, so that the page can say it in a heading.</param>
/// <param name="Unclear">The question has several meanings, and <c>Suggestions</c> are those. Otherwise they are only examples of what works.</param>
public sealed record Reading(AskQuery? Query, string Message = "", IReadOnlyList<AskQuery>? Suggestions = null, bool Unclear = false, Why Why = Why.Unclear)
{
    public IReadOnlyList<AskQuery> Choices => Suggestions ?? [];
}

/// <summary>
/// Reads a question with fixed rules: no AI, no network, no database. <see cref="AskWording"/> first turns natural wording into the phrases
/// known here. Then each rule takes the words it understands out of the text. If a
/// word is left that no rule took, and that isn't on the short list of words that change nothing, there is no answer. A question with
/// several meanings is answered with those meanings as choices. So no word is dropped quietly.
/// </summary>
public sealed class AskReader
{
    // ---------- Words ----------
    internal const string Customers = "customers?|clients?|people|persons?", Policies = "policy|policies", Claims = "claims?", Records = $"(?:{Customers}|{Policies}|{Claims})";
    internal const string Regions = "north|south|east|west|central", Women = "women|woman|females?", Men = "men|man|males?";
    internal const string Types = "health|medical|motor|car|auto|home|house|life", Statuses = "paid|approved|pending|undecided|rejected|denied|declined";
    internal const string N = @"\d+(?:\.\d+)?", Y = @"(?:19|20)\d\d";
    internal const string Category = "(?:policy|insurance) (?:types?|kinds?)|(?:types?|kinds?)(?: of (?:policy|policies|insurance))?|(?:claims? )?status(?:es)?|(?:customer )?age[ -](?:groups?|ranges?|bands?)|regions?|areas?|genders?|sex";
    private const string Times = "years?|quarters?|months?", Time = $"(?:(?:claim|join|start|end) )?(?:{Times})";
    internal const string Dimension = $"(?:{Category}|{Time})", Grouping = $"(?:{Category}|ages?|{Time})";
    internal const string Months = "january|february|march|april|may|june|july|august|september|october|november|december|jan|feb|mar|apr|jun|jul|aug|sept|sep|oct|nov|dec";
    internal const string Point = $"(?:(?:{Months}) (?:of )?{Y}|{Y}-(?:0[1-9]|1[0-2])|(?:q[1-4]|(?:first|second|third|fourth|last) quarter) (?:of )?{Y}|{Y}|(?:last|this|next) (?:year|quarter|month))";
    private const string Starting = "starts?|started|starting|begins?|began|beginning", Ending = "ends?|ended|ending|expires?|expired|expiring", Joining = "joins?|joined|joining|signed up|sign up";
    private const string Subject = $"(?:(?<verb>{Starting}|{Ending}|{Joining}|(?:claim|join|start|end) dates?) )?";
    internal const string Bound = $"(?:(?:(?<over>over|above|exceed(?:s|ing)?|(?:more|greater|larger|bigger|higher|older) than|over the age of)|(?<under>under|below|(?:less|fewer|smaller|lower|younger|cheaper) than|under the age of)|(?<least>at least)|(?<most>at most|up to)|(?<exact>exactly|equal to)) (?<n>{N})|(?<n>{N}) (?:and|or) (?:(?<least>over|above|older|more)|(?<most>under|below|younger|less))|(?:between|from) (?<n>{N}) (?:and|to) (?<to>{N})|(?<n>{N})(?:-| to )(?<to>{N}))";
    private const string Made = "(?:(?:have|has|had) )?(?:made|filed|submitted|bought)";
    private const string HowMany = @"(?:(?<no>no|0)|(?:more than|over) (?<gt>\d+)|at least (?<ge>\d+)|(?<ge>\d+) or more|(?:no|not) more than (?<le>\d+)|(?<ge>\d+)(?:-| to )(?<le>\d+)|(?:fewer|less) than (?<lt>\d+)|(?:at most|up to) (?<le>\d+)|between (?<ge>\d+) and (?<le>\d+)|(?:exactly )?(?<eq>(?!(?:19|20)\d\d )\d+)|an?|any|some)";

    /// <summary>Words that change nothing once all the others are understood. "or", "not", "than" and "each" do change something, so they aren't here.</summary>
    private static readonly HashSet<string> Empty = [.. """
        a an the and of for in on at to from by with that which who what is are was were be been do does did have has had we our us you i me my it they their them there will
        show give tell list find get gets got see display can could please would want need how many file files filed submit submitted make makes made come comes came bring brings live lives living receive received saw seen
        insurance still currently now so far ever all data happen happened occur occurred
        calculate compute determine provide know like exist exists hello hi verity thanks thank ,
        """.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries)];

    internal static Regex Phrase(string words) => new($@"(?<!\S)(?:{words})(?!\S)", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

    /// <summary>What people ask for that the three tables don't hold. Each reason is true for any question with the word.</summary>
    private static readonly (Regex Words, string Reason, Why Why)[] Missing =
    [
        (Phrase("agents?|brokers?|branch|branches|advis[eo]rs?|channels?|employees?"), "The loaded data has no agents, brokers or branches.", Why.Missing),
        (Phrase("why|causes?|caused|reasons?|because"), "Verity can show the numbers, but the data doesn’t say why something happened.", Why.Missing),
        (Phrase("renewals?|renewed|renew|lapsed?|cancel|cancell?ed|cancellations?"), "The loaded data doesn’t say whether a policy was renewed or cancelled.", Why.Missing),
        (Phrase("fraud|fraudulent|discounts?|commissions?|refunds?|refunded|deductibles?|currency|dollars?|euros?|pounds?"), "The loaded data doesn’t hold that. It has regions, ages, genders, premiums, dates, claim amounts and claim statuses.", Why.Missing),
        (Phrase("names?|address|addresses|emails?|phones?|telephones?"), "Verity answers about groups. The loaded data has no names or contact details.", Why.Missing),
        (Phrase("policy status(?:es)?|status of (?:the |a |our )?(?:policy|policies)"), "A policy has no status in the loaded data, only a start date and an end date. A claim has a status.", Why.Missing),
        (Phrase("(?:the |at )(?:end|start|beginning|middle|close) of|at (?:the )?(?:end|start|beginning)(?! dates?)"), "Verity works with whole months, quarters and years, not with their beginning or end. Write “active in December 2024” or “before 2025”.", Why.Unclear),
        (Phrase("the last (?:year|quarter|month)(?! (?:of )?(?:19|20)\\d\\d)"), "Verity can’t tell whether that means the calendar year, quarter or month before this one, or the time up to today. Write “last year”, or a start such as “since March 2025”.", Why.Unclear),
        (Phrase("the next (?:year|quarter|month)"), "Verity can’t tell whether that means the calendar year, quarter or month after this one, or the time from today. Write “next year”, or a time such as “in January 2027”.", Why.Unclear),
        (Phrase($"by (?:the )?(?:customer|client|person|policy|claim)(?! (?:types?|kinds?|status|amounts?|sizes?|values?|costs?|prices?|counts?|years?|quarters?|months?|dates?|age)(?!\\S))|{Records} by (?:the |their )?(?:total|average|avg|mean|median|number|highest|lowest|largest|smallest)|(?:top|bottom|highest|lowest|largest|biggest|smallest) \\d+ (?:(?:largest|biggest|highest|smallest|lowest|most expensive|cheapest|{Types}|{Statuses}) )*(?:{Records}|{Women}|{Men})(?! (?:types?|kinds?|status|age)(?!\\S))"), "Verity answers about groups, such as regions or policy types, not about single customers, policies or claims.", Why.Records),
        (Phrase($"(?:(?:which|what) {Records}|who) (?:have|has|had|made|filed) (?:the )?(?:most|fewest|least) (?:{Policies}|{Claims})(?!.* or )"), "Verity answers about groups, such as regions or age groups, not about single customers, policies or claims.", Why.Records),
        (Phrase($"amounts? of (?:(?!claims?(?!\\S))\\S+ )*?(?:{Customers}|{Policies})"), "“Amount” could mean how many there are, or money. Ask “how many policies”, or for the total or average premium.", Why.Unclear),
        (Phrase($"(?:monthly|quarterly|weekly|daily) (?:(?:insurance|policy|{Types}) )*premiums?"), "A premium is the price of a policy for one whole year. The loaded data has no price for a month or a quarter.", Why.Missing),
        (Phrase("settle|settled|settlement|processed|processing"), "The loaded data has the date of a claim, but not when it was decided or paid.", Why.Missing),
    ];
    internal const string NoForecast = "Verity describes the data that is loaded. It doesn’t predict, forecast or estimate.";
    private static readonly Regex
        Predicting = Phrase("predict(?:s|ed|ing|ions?)?|forecast(?:s|ed|ing)?|project(?:s|ed|ing|ions?)?|expect(?:s|ed|ing|ations?)?|estimat(?:es?|ed|ing|ions?)|anticipat(?:es?|ed|ing)|extrapolat(?:es?|ed|ing|ions?)|outlook|tomorrow|likely|likelihood|probability|chance|risks?|risky"),
        Will = Phrase("will(?! (?:you|verity)(?!\\S))|shall|going to|\\S+'ll"), // not "will you show me"
        Later = Phrase("future|(?:up)?coming (?:years?|quarters?|months?|claims?|premiums?)"), Unfinished = Phrase("(?:this|next) (?:\\S+ )?(?:years?|quarters?|months?)"),
        // When a loaded policy starts and ends is written down, so asking for it isn't a forecast.
        PolicyDates = Phrase($"{Starting}|{Ending}|(?:start|end) dates?|active|in force"), PolicyEnds = Phrase($"{Ending}|end dates?");
    private const string YearOrAmount = "Verity can’t tell whether that number is a year or an amount. For years, write “from 2023 to 2025” or “since 2024”. For amounts, write “with claim amount over 2000” or “with premium over 2000”.";
    private static bool IsYear(decimal n) => n is >= 1990 and <= 2100 && n % 1 == 0;
    private const string PremiumIsAPrice = "The premium is the agreed price of a policy for one year. The loaded data doesn’t say whether anyone paid it, so Verity can’t tell what was collected, earned or is still owed.";

    private static readonly Regex
        Money = Phrase("premiums? (?:(?:did|do|have|has) (?:we|you|they|customers|people) |was |were |is |are |has been |have been )?(?:pay|paid|collect|collected|receive|received|earn|earned)|(?:pay|pays|paid|paying|collect|collected|earn|earned|receive|received)(?: (?:the|a|in|more|less|most|highest|lowest|total|average|much|annual))* premiums?|premium (?:income|revenue|payments?)|premiums? (?:is |are |was |were )?(?:still )?(?:outstanding|unpaid|overdue|due|owed)|(?:outstanding|unpaid|overdue|late) (?:\\S+ )?premiums?|overdue|arrears|instal?lments?|payment status|income|revenue|profits?|profitable|loss ratio|earnings"),
        TwoThings = Phrase($"(?<before>\\S+) (?:and|or|,|, and|than|vs|versus) (?:(?:the|their|our|all|active|expired|new|{Types}|{Statuses}) )*(?<b>{Records}|{Women}|{Men})(?! (?:types?|kinds?|status|amounts?|dates?|sizes?|values?|counts?|months?|quarters?|years?|age)(?!\\S))"),
        TwoQuestions = Phrase("and (?:what|how|which)"), AndTheTotal = Phrase("(?:and|,) (?:the |their |our )?totals?"),
        PaidOut = Phrase("payouts?|(?:pay|paid|paying) out|(?<=(?:did|have|do|has) (?:we|you|they) )(?:pay|paid)"),
        Having = Phrase($"(?:(?:who|that|and|but|,) )*(?:(?:with|have|has|had|having|holds?|holding|owns?|(?:and|but|,|with|have|has|had|having|holds?|holding|owns?|{Made}) {HowMany}|{Made})|(?<no>without(?: an?| any)?|(?:do|does|did) not have(?: an?| any)?|(?:have |has )?never (?:had|made|filed|submitted|bought|held)(?: an?| any)?)) (?<words>(?:(?:{Types}|{Statuses}) )*)(?:(?:insurance )?(?:(?<policy>{Policies})|(?<claim>{Claims})(?: (?<after>{Statuses}))?)|(?<=(?:{Types}) )(?<policy>insurance))(?: at all)?(?! (?:amounts?|sizes?|values?|costs?|types?|status|dates?|per|{Statuses})(?!\\S))"),
        Both = Phrase($"(?:with|have|has|had|having|holds?|holding|owns?) (?:both (?:an? )?(?<a>{Types}) and (?:an? )?(?<b>{Types})|an? (?<a>{Types}) and an? (?<b>{Types}))(?: insurance)? (?:policy|policies)(?! types?(?!\\S))"),
        Active = Phrase($"(?:(?<cover>cover) )?(?:active|in force)(?:(?: right)? now| today| (?:in |during )?(?<a>{Point})| from (?<a>{Point}) to (?<b>{Point}))?"),
        Expired = Phrase("(?<cover>cover) that has expired|(?:has|have|are|is) (?:already )?expired|expired(?= (?:\\S+ )?(?:policies|policy)(?!\\S))"),
        Aging = Phrase($"(?:(?:aged?|ages) )?{Bound} (?:years? olds?|years of age)|(?:aged?|ages|customer age|age of) {Bound}|aged (?<n>{N})|(?:(?<over>older than|over the age of)|(?<under>younger than|under the age of)) (?<n>{N})(?: years)?|(?<n>{N}) (?:and|or) (?:(?<least>older)|(?<most>younger))"),
        Named = Phrase($"(?:with|have|has|having|where|whose|and|,)(?: an?| the| their)? (?:(?<premium>premiums?)|(?<amount>claim amounts?|amounts?)|(?:customer )?age)(?: is| of| was)? {Bound}"),
        Unnamed = Phrase($"(?:(?:costs?|costing|worth) )?{Bound}(?<records> {Records})?"),
        Between = Phrase($"{Subject}(?:(?<bare>between) (?<a>{Point}) and (?<b>{Point})|(?:from )?(?<a>{Point}) (?:to|through) (?<b>{Point})|(?:in |during |for )?(?<a>{Y})-(?<b>{Y}))"),
        Since = Phrase($"{Subject}(?:(?:since|(?:in|on) or after|(?<after>after)|(?<before>before)) (?<a>{Point})|from (?<a>{Point}) on(?:wards?)?|(?:from )?(?<a>{Point}) (?:to|until|till|through) (?:now|today|date))"),
        SeveralTypes = Phrase($"(?:{Types}) (?:and|or) (?:an? )?(?:{Types})(?: insurance)? (?:policy|policies)"),
        Years = Phrase($"{Subject}(?:(?:in|during|for|from) )?(?<y>{Y})(?: , (?<y>{Y}))+(?: ,)? and (?<y>{Y})"),
        In = Phrase($"{Subject}(?:(?:in|during|for|of|from) )?(?:the )?(?<a>{Point})(?:(?: and| ,|(?<or> or| vs| versus| than|(?: ,)? compared (?:to|with)))(?: in)? (?<b>{Point}))?"),
        Verb = Phrase($"(?<verb>{Starting}|{Ending}|{Joining})(?! (?:{Times})(?!\\S))|new(?= (?:(?:{Types}) )?(?:(?<customer>customers)|policies))"),
        ByWhen = Phrase($"by {Point}"), Joined = new("^(?:and|but|,) ", RegexOptions.CultureInvariant), AverageRecords = Phrase($"(?:average|avg|mean) (?:(?:{Types}|{Statuses}|monthly|quarterly|yearly|annual) )*claims(?! (?:amounts?|sizes?|values?|costs?)(?!\\S))"),
        AmountOfClaims = Phrase($"(?<!claim )amounts? of(?: \\S+)*? claims"),
        NumberAndYear = Phrase($@"(?<!(?:between|from) )(?<n>{N}) (?:and|or) {Y}"), LimitOrYear = Phrase($"(?:over|above|under|below|at least|at most|up to|exactly|(?:more|less|fewer|greater|larger|bigger|higher|smaller|lower) than) {Y}"),
        Except = new($@"\G(?: (?:and|or|,|the|their|a|an|{Records}))*(?: |$)", RegexOptions.CultureInvariant), Plainly = new(@"\G(?:(?:and|with|,) )*(?:in|from|for|with|where|region|gender|policy type|claim|customer age|premium)(?!\S)", RegexOptions.CultureInvariant),
        OneRecord = Phrase($"(?<=^)(?:which|what) (?:{Policies}|{Claims})(?! (?:types?|kinds?|status)(?!\\S))"), ListLike = Phrase("(?<=^)(?:which|who|whose|(?:show|give|get|display)(?: me| us)? all)|list|find"),
        Often = Phrase("(?:the )?most (?:(?<often>often|frequently)|common|frequent|popular)|(?:the )?least (?:(?<often>often|frequently)|common|frequent|popular)|busiest|quietest"),
        Pers = Phrase($"(?:(?<policy>{Policies})|(?<claim>{Claims}))(?: do we (?:see|have|get))? (?:per|for each|for every) (?<of>customer|policy)(?! (?:types?|kinds?|status|age)(?!\\S))|(?:(?<policy>{Policies})|(?<claim>{Claims})) (?:does|do) (?:the |an )?average (?<of>customer|policy)(?: (?:have|make|hold|own|file))?"),
        Shares = Phrase("(?:share|percentage|percent|proportion|fraction) of(?<all> all)?|(?<rate>rejection rate)(?: (?:of|for))?"),
        Counting = Phrase($"how many(?: of(?: the| our)?)?|(?:total |overall )?(?:number|count) of|(?<of>claim|policy|customer) counts?|count(?= (?:the |our |all )*{Records})|total(?= (?:_+ )*(?:customers|policies|people))"),
        FirstHigh = Phrase("(?:from )?(?:highest|largest|biggest|most|high) (?:first|to (?:lowest|low|smallest|least))|descending"),
        FirstLow = Phrase("(?:from )?(?:lowest|smallest|fewest|low|least) (?:first|to (?:highest|high|largest|most))|ascending"),
        Best = Phrase($@"(?:(?:top|highest|largest|biggest)|(?<low>bottom|lowest|smallest)) (?<top>\d+) (?<dims>{Dimension})|(?:top|(?<low>bottom)) (?<top>\d+)"),
        Which = Phrase($@"(?:which|what) (?:(?<top>\d+) )?(?<dims>{Dimension})|(?<=^(?:what (?:is|are) )?(?:the )?)(?:(?<top>\d+) )?(?<dims>{Dimension})(?= (?:with the|by (?!(?:{Times})(?!\S))))"), // also "region with the most claims"
        By = Phrase($"(?:(?:for |in |within |across )?(?:each|every)|by|per|across(?: all)?(?: the)?) (?<dims>{Grouping}(?:(?: ,| ,? ?and)(?: by)?(?: each)? {Grouping})*)"),
        SplitBy = Phrase($"(?<dims>{Dimension})(?= (?:split|breakdown|distribution)(?!\\S))|(?<dims>monthly|quarterly|yearly|annually)(?! (?:policy )?premiums?(?!\\S))|(?:month by |year by )(?<dims>month|year)"),
        Loose = Phrase($"(?<dims>{Dimension})"),
        Broken = Phrase("split(?! between)|spread(?! of)|distributed|divided(?! by (?:the |our )?(?:customers|policies|claims)(?!\\S))|breakdown|distribution|break down|broken down|grouped"), Sorted = Phrase("sorted|sort|order|ordered|rank|ranked"), SortedByName = Phrase($"(?:sorted|sort|order|ordered) by {Grouping}"),
        OverTime = Phrase("over time|over the years|trends?|changed?|changing"),
        Averages = Phrase("(?:on )?(?:average|avg|mean)"), Totals = Phrase("(?:in )?totals?|sum(?: of)?|combined|overall|together"), Medians = Phrase("median"), Deviations = Phrase("standard deviation(?: of)?"),
        Most = Phrase("most|(?<low>fewest|least)"), Extreme = Phrase("highest|largest|biggest|greatest|maximum|max|(?<low>lowest|smallest|minimum|min)"),
        Expensive = Phrase("(?:(?<more>more |(?<low>less ))|most |(?<low>least ))?(?:expensive|costly)|(?<low>cheapest|(?<more>cheaper))"),
        Premium = Phrase("(?:annual |yearly )?(?:policy )?premiums?|policy (?:prices?|costs?)|(?:prices?|costs?) of(?: an?| the| our)?(?= (?:_+ )*(?:policy|policies))|(?<=(?:policy|policies) )costs?"),
        Amount = Phrase($"claims? (?:amounts?|sizes?|values?|costs?)|(?:amounts?|sizes?|values?|costs?) of(?: an?| the| our| all)*(?= (?:_+ )*claims?)|amounts?(?: claimed)?"),
        Age = Phrase("(?:customer )?ages?|how old"), HowMuchPremium = Phrase("how much premium"),
        Compare = Phrase("compared?|comparison|vs|versus|(?<!other )than|differ|split between"), More = Phrase("(?:more|higher|lower|bigger|larger|smaller|greater|fewer|less)"),
        CompareWords = Phrase("(?:compared?|comparison)(?: of| to| with)?|vs|versus|than|or|split between|differ(?: between)?|(?:more|less)(?! (?:expensive|costly)(?!\\S))|higher|lower|bigger|larger|smaller|greater|fewer"),
        Nouns = Phrase($"(?<customer>{Customers})|(?<policy>{Policies})|(?<claim>{Claims})"),
        Verbs = Phrase("is|are|was|were|has|have|had|get|gets|got|come|comes|came|live|lives");

    private static readonly (Field Field, Regex Words)[] Values =
    [
        (Field.Region, ListOf($"(?:in |from )?(?:the )?(?:{Regions})(?: regions?)?", "(?:the )?regions?")),
        (Field.Gender, ListOf($"{Women}|{Men}|(?<=gender (?:\\S+ )*)other(?! than)", "genders?")),
        (Field.Type, ListOf($"(?:{Types})(?: insurance)?", "(?:policy |insurance )?types?")),
        (Field.Status, ListOf($"{Statuses}|(?:awaiting|waiting for) (?:an? )?(?:decision|approval)", "(?:claim )?status(?:es)?(?: of| is)?")),
    ];
    private static Regex ListOf(string value, string label) => Phrase(
        $"(?<not>(?:is |are |was |were |has |have )?(?:been )?(?:not|non|excluding|except(?: for)?|apart from) (?:yet )?(?:been )?(?:the )?)?(?:{label} )?(?<not>other than )?(?<v>{value})(?:(?: ,| ,? ?(?:and|or|vs|versus)) (?<v>{value}))*");

    private static readonly IReadOnlyList<AskQuery> Examples =
    [
        new(new Calculation(Aggregate.Average, Field.Amount), [new(Field.AgeGroup)], []),
        new(new Count(Entity.Claims), [new(Field.Region)], []),
        new(new Calculation(Aggregate.Total, Field.Premium), [new(Field.Type)], []),
    ];

    // ---------- What was found ----------
    private sealed record Found(int At, Filter Filter);
    private sealed record Dated(int At, Field? Field, DateOnly? From, DateOnly? Before);
    /// <summary>What a later "over 60" or "who joined" can be about: a kind of record, a number, or neither.</summary>
    private sealed record Mark(int At, Entity? Entity, Field? Field = null);

    private readonly string _all;           // the question in plain lower case, one space between words
    private readonly StringBuilder _text;   // the same, with what is understood blanked out as "____"
    private readonly List<int> _starts = []; // where each word of the question begins in both
    private readonly string[] _words;       // the question's own words, before AskWording
    private readonly bool _goesOn; // there is more after a question mark or a semicolon
    private readonly DateOnly _today;
    private readonly List<Found> _filters = [];
    private readonly List<Dated> _periods = [];
    private readonly List<(Field? Field, Grain? Grain)> _by = [];
    private readonly List<Mark> _marks = [];
    private Order _order = Order.None;
    private int? _top;

    private AskReader(string question, DateOnly today)
    {
        _today = today;
        _goesOn = Regex.IsMatch(question, @"[?;]\W*(?!(?:thanks|thank you|please|verity)\W*$)\w", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        _words = Split(question);
        _all = AskWording.Plain(string.Join(' ', _words));
        for (var at = 0; at >= 0 && _all.Length > 0; at = _all.IndexOf(' ', at) is >= 0 and var space ? space + 1 : -1) _starts.Add(at);
        _text = new(_all);
    }

    private static readonly string[] Digits = ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten"];
    private static readonly Regex Thousands = new(@"(?<=^\d{1,3}(,\d{3})*),(?=\d{3}(,|\D|$))", RegexOptions.CultureInvariant);

    /// <summary>The question's own words in plain lower case.</summary>
    internal static string[] Split(string question) => [.. question.Replace('’', '\'').Replace('‘', '\'').Replace('–', '-').Replace('—', '-').ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .Select(w => Plain(w).TrimStart()).Where(w => w.Length > 0)]; // not a question mark on its own

    private static string Plain(string word)
    {
        word = Thousands.Replace(word.Trim('?', '!', '.', ':', ';', '"', '(', ')'), "");
        var comma = word.EndsWith(',') ? " ," : "";
        word = word.TrimEnd(',', '?', '.');
        return (Array.IndexOf(Digits, word) is >= 0 and var digit ? $"{digit + 1}" : word switch
        {
            "what's" or "whats" => "what is",
            "don't" => "do not",
            "doesn't" => "does not",
            "didn't" => "did not",
            "haven't" => "have not",
            "hasn't" => "has not",
            "aren't" => "are not",
            "isn't" => "is not",
            "wasn't" => "was not",
            "weren't" => "were not",
            "we've" => "we have",
            "i'd" => "i would",
            "how's" => "how is",
            "women's" or "men's" or "customer's" or "policy's" or "claim's" or "region's" => word[..^2],
            "customers'" or "policies'" or "claims'" or "regions'" => word[..^1],
            "year's" => "year",
            "quarter's" => "quarter",
            "month's" => "month",
            _ => word,
        }) + comma;
    }

    public static Reading Read(string question, DateOnly today)
    {
        try
        {
            return new AskReader(question, today).Read();
        }
        catch (InvalidQuery e)
        {
            return new(null, e.Message, Why: e.Why);
        }
    }

    private Reading Read()
    {
        var recorded = PolicyDates.IsMatch(_all) && Regex.IsMatch(_all, "polic(?:y|ies)") && !_all.Contains("claim", StringComparison.Ordinal);
        var will = Will.IsMatch(_all);
        var ahead = Later.IsMatch(_all) || will && (Unfinished.IsMatch(_all) || Regex.Matches(_all, Y).Any(y => Whole(y.Value) >= _today.Year));
        if (Predicting.IsMatch(_all) || ahead && !recorded)
            return new(null, NoForecast, [new(new Count(Entity.Claims), [new(Field.ClaimDate, Grain.Year)], []), new(new Calculation(Aggregate.Average, Field.Amount), [new(Field.ClaimDate, Grain.Year)], []),
                new(new Count(Entity.Policies), [], [new During(Field.EndDate, new(_today.Year + 1, 1, 1), new(_today.Year + 2, 1, 1))])], Why: Why.Missing);
        foreach (var (words, reason, kind) in Missing)
            if (words.IsMatch(_all)) return new(null, reason, Examples, Why: kind);
        if (Money.IsMatch(_all))
            return new(null, PremiumIsAPrice, [new(new Calculation(Aggregate.Total, Field.Premium), [new(Field.Type)], []), new(new Calculation(Aggregate.Average, Field.Premium), [new(Field.Gender)], [])], Why: Why.Missing);

        if (_goesOn || TwoQuestions.IsMatch(_all)) throw OneAtATime();
        if (ByWhen.IsMatch(_all)) throw new InvalidQuery("Verity can’t tell which time “by” means. Write “in 2024”, “before 2025” or “by year”.");

        // ---------- Take out what is understood, the longest and clearest phrases first ----------
        var has = new List<(int At, Has Has)>();
        Take(Both, m =>
        {
            var (a, b) = (ValueOf(m.Groups["a"].Value), ValueOf(m.Groups["b"].Value));
            if (a == b) throw new InvalidQuery("Those are two words for the same policy type. Write “with at least 2 motor policies”, for example.");
            has.Add((m.Index, new(Entity.Policies, 1, null, [new(Field.Type, [a])])));
            has.Add((m.Index + m.Value.IndexOf(" and ", StringComparison.Ordinal) + 1, new(Entity.Policies, 1, null, [new(Field.Type, [b])])));
        });
        Take(Having, m =>
        {
            if (has.Count > 0 && has[^1].Has.Max == 0 && Regex.IsMatch(m.Value, "^(?:and|,) (?:an?|any|some|[0-9]) ")) throw new InvalidQuery("Verity can’t tell whether “without” is about both. Write “with no policies and with no claims”.");
            has.Add((m.Index, ReadHas(m)));
        });
        if (NumberAndYear.Matches(_all).Any(m => !IsYear(Amounts(m.Groups["n"].Value)))) throw new InvalidQuery(YearOrAmount);
        var paidOut = Take(PaidOut, m => _filters.Add(new(m.Index, new Is(Field.Status, ["paid"]))));
        var covers = new List<(int At, bool Named)>();
        var undated = false; // "active", without a time of its own
        Take(Active, m =>
        {
            var (from, before) = m.Groups["a"].Success ? Range(m) : (_today, _today.AddDays(1));
            undated |= m.Value is "active" or "in force";
            _filters.Add(new(m.Index, new Cover(from, before)));
            covers.Add((m.Index, m.Groups["cover"].Success));
        });
        var numbers = new List<(int At, Number Limit)>();
        Take(Aging, m => _filters.Add(new(m.Index, ReadBound(m, Field.Age))));
        Take(Named, m => _filters.Add(new(m.Index, ReadBound(m, m.Groups["premium"].Success ? Field.Premium : m.Groups["amount"].Success ? Field.Amount : Field.Age))));

        if (LimitOrYear.IsMatch(_text.ToString())) throw new InvalidQuery(YearOrAmount);
        var verbs = new List<(int At, Field Field)>(); // to check later that it is a policy that starts, and a customer who joins
        var versus = false;                            // two periods next to each other, to be compared
        Grain? grain = null;
        var spanned = false;                           // two periods joined by "and"
        void Period(Match m, DateOnly? from, DateOnly? before)
        {
            var field = m.Groups["verb"].Success ? DateField(m.Groups["verb"].Value) : (Field?)null;
            if (field is { } f && !m.Groups["verb"].Value.Contains(" date", StringComparison.Ordinal)) verbs.Add((m.Index, f));
            _periods.Add(new(m.Index, field, from, before));
        }
        Take(Between, m =>
        {
            if (m.Groups["bare"].Success && !m.Groups["verb"].Success && Regex.IsMatch(m.Groups["a"].Value + m.Groups["b"].Value, "^[0-9]+$"))
                throw new InvalidQuery(YearOrAmount);
            var (from, before) = Range(m);
            Period(m, from, before);
        });
        Take(Since, m =>
        {
            var (from, before, _) = ReadPoint(m.Groups["a"].Value, _today);
            if (m.Groups["before"].Success) Period(m, null, from);
            else Period(m, m.Groups["after"].Success ? before : from, null);
        });
        Take(Years, m =>
        {
            int[] years = [.. m.Groups["y"].Captures.Select(c => Whole(c.Value)).Order()];
            if (years[^1] - years[0] != years.Length - 1 || years.Distinct().Count() != years.Length) throw new InvalidQuery("Verity can compare or add up periods of the same length that follow each other, such as 2024 and 2025.");
            (grain, spanned) = (Grain.Year, true);
            Period(m, new(years[0], 1, 1), new(years[^1] + 1, 1, 1));
        });
        Take(In, m =>
        {
            var a = ReadPoint(m.Groups["a"].Value, _today);
            if (!m.Groups["b"].Success) { Period(m, a.From, a.Before); return; }
            var b = ReadPoint(m.Groups["b"].Value, _today);
            var (first, second) = a.From < b.From ? (a, b) : (b, a);
            if (a.Grain != b.Grain || first.Before != second.From) throw new InvalidQuery("Verity can compare or add up periods of the same length that follow each other, such as 2024 and 2025.");
            (versus, grain, spanned) = (versus || m.Groups["or"].Success, a.Grain, !m.Groups["or"].Success);
            Period(m, first.From, second.Before);
        });
        Take(Expired, m =>
        {
            _filters.Add(new(m.Index, new Cover(_today, _today.AddDays(1), true)));
            covers.Add((m.Index, m.Groups["cover"].Success));
        });
        Take(Unnamed, m => numbers.Add((m.Index, m.Groups["records"].Success ? throw new InvalidQuery("Verity can’t limit groups by how many records they have. Ask for the number for each group instead.") : ReadBound(m, Field.Age))));
        if (undated && _periods.FirstOrDefault(x => x.Field is null) is { } spell) // "active policies in 2024"
        {
            if (spell is not { From: { } from, Before: { } before } || _periods.Count > 1 || Regex.IsMatch(_all, "claim")) throw new InvalidQuery("Verity can’t tell what that time is about. Write “policies active in 2024” or “policies active today”.");
            _filters[_filters.FindIndex(f => f.Filter is Cover)] = new(spell.At, new Cover(from, before));
            _periods.Remove(spell);
        }
        var waiting = new List<Field>(); // a verb without a time
        var isNew = false;
        Take(Verb, m =>
        {
            var field = m.Groups["verb"].Success ? DateField(m.Groups["verb"].Value) : m.Groups["customer"].Success ? Field.JoinDate : Field.StartDate;
            if (m.Groups["verb"].Success) verbs.Add((m.Index, field));
            else isNew = true;
            waiting.Add(field);
        });

        var listing = ListLike.IsMatch(_all);
        var often = false;
        Take(Often, m =>
        {
            often |= m.Groups["often"].Success;
            Rank(m.Value.Contains("least", StringComparison.Ordinal) || m.Value == "quietest" ? Order.Low : Order.High);
        });
        var common = _order != Order.None;
        (Entity What, Entity Of)? per = null;
        Take(Pers, m => per = per is null ? (EntityOf(m), m.Groups["of"].Value == "policy" ? Entity.Policies : Entity.Customers) : throw OneAtATime());
        (int End, bool All, bool Rate)? share = null;
        Take(Shares, m => share = share is null ? (m.Index + m.Length, m.Groups["all"].Success, m.Groups["rate"].Success) : throw OneAtATime());
        var counts = new List<(int At, Entity? Of)>();
        Take(Counting, m => counts.Add((m.Index, m.Groups["of"].Value switch { "claim" => Entity.Claims, "policy" => Entity.Policies, "customer" => Entity.Customers, _ => null })));

        // ---------- Groups and order ----------
        var sortedByName = SortedByName.IsMatch(_all);
        Take(FirstHigh, _ => Rank(Order.High));
        Take(FirstLow, _ => Rank(Order.Low));
        var top = false;
        Take(Best, m =>
        {
            _top = Whole(m.Groups["top"].Value);
            if (!m.Value.StartsWith("top", StringComparison.Ordinal)) Rank(m.Groups["low"].Success ? Order.Low : Order.High);
            else if (_order == Order.Low) throw new InvalidQuery("Verity can’t tell whether you want the highest or the lowest. Write “top 3” or “bottom 3”.");
            top |= _order == Order.None; // "top 3 with the lowest premium" may still turn it round
            if (m.Groups["dims"].Success) AddGroups(m);
        });
        var which = Take(Which, m =>
        {
            if (m.Groups["top"].Success) _top = Whole(m.Groups["top"].Value);
            AddGroups(m);
        });
        Take(By, AddGroups);
        Take(SplitBy, AddGroups);
        var sorted = Take(Sorted);
        var broken = Take(Broken);
        var compare = versus || Compare.IsMatch(_text.ToString()) || More.IsMatch(_text.ToString()) && _text.ToString().Contains(" or ", StringComparison.Ordinal);
        if (sorted || common || compare) Take(Loose, AddGroups);
        var overTime = Take(OverTime);

        // ---------- Categories ----------
        var compared = false;
        var sides = new List<(int First, int Last)>();
        var joined = new List<Field>(); // "men and women"
        var exceptions = new List<int>(); // where each "not ..." ends
        foreach (var (field, words) in Values)
        {
            var found = new List<(int At, bool Not, string[] Values, int Last)>();
            Take(words, m =>
            {
                found.Add((m.Index, m.Groups["not"].Success, [.. m.Groups["v"].Captures.Select(c => ValueOf(c.Value)).Distinct()], m.Groups["v"].Captures[^1].Index));
                if (!m.Groups["not"].Success && m.Groups["v"].Captures.Count > 1 && m.Value.Contains(" and ", StringComparison.Ordinal)) joined.Add(field);
                if (m.Groups["not"].Success) exceptions.Add(m.Index + m.Length);
            });
            if (field == Field.Gender) _marks.AddRange(found.Select(f => new Mark(f.At, Entity.Customers)));
            if (found.Count == 0) continue;
            string[] all = [.. found.SelectMany(f => f.Values).Distinct()];
            if (compare && all.Length > 1 && !found.Any(f => f.Not))
            {
                if (!_by.Contains((field, null))) _by.Add((field, null));
                compared = true;
                sides.Add((found[0].At, found[^1].Last));
            }
            else if (found.Count > 1) throw new InvalidQuery($"Verity can’t tell how the parts about {Schema.Of(field).Label} belong together. Ask for them one at a time, or compare them, such as “{Schema.Of(field).Values[0]} or {Schema.Of(field).Values[1]}”.");
            _filters.Add(new(found[0].At, new Is(field, all, found[0].Not)));
        }
        if (grain is not null && (versus || compare && !compared))
        {
            if (!_by.Any(g => g.Grain is not null)) _by.Add((null, grain));
            compared = true;
        }
        int[] limits = [.. _filters.Select(f => f.At), .. _periods.Select(x => x.At), .. has.Select(h => h.At), .. numbers.Select(n => n.At)];
        // "women over 60 than men": the limit is about one side only. "women have more motor claims than men": it is about both.
        if (sides.Any(s => limits.Any(at => at > s.First && at < s.Last && !More.IsMatch(_all[s.First..at])))
            || sides.Count > 0 && _all.IndexOf(" more ", StringComparison.Ordinal) is >= 0 and var more && sides.Any(s => more < s.First && limits.Any(at => at > s.First && at < s.Last)))
            throw new InvalidQuery("Verity can only compare two groups under the same limits. Ask for each of them on its own.");
        if (compared && Phrase("or").Matches(_text.ToString()).Any(m => !sides.Any(s => m.Index > s.First && m.Index < s.Last)))
            throw new InvalidQuery("Verity can’t join different kinds of limits with “or”. Ask for each of them on its own.");
        foreach (var end in exceptions) // "excluding women over 60" and "except the north and women"
        {
            var next = end + Except.Match(_all, end).Length;
            if (_filters.Select(f => f.At).Concat(numbers.Select(n => n.At)).Contains(next) && !Plainly.IsMatch(_all, next))
                throw new InvalidQuery("Verity can’t tell how much of that should be left out. Name one thing to leave out, at the end of the question.");
        }
        var sized = compared && Phrase("higher|lower|bigger|larger|smaller|greater").IsMatch(_text.ToString()); // "are claims higher in the north": more of them, or larger ones?
        if (compared) Take(CompareWords);
        else if (_by.Count > 0) Take(Phrase("compare|comparison(?: of)?"));

        // ---------- The number itself ----------
        var aggregates = new List<Aggregate>();
        var fields = new List<Field>();
        var howMuch = HowMuchPremium.IsMatch(_all) || paidOut;
        var money = Take(Phrase("how much")) || paidOut;
        if (counts.Count > 0 && (money || AndTheTotal.IsMatch(_all))) throw OneAtATime();
        if (Take(Averages) && per is null) aggregates.Add(Aggregate.Average);
        if (Take(Deviations)) aggregates.Add(Aggregate.StandardDeviation);
        if (Take(Medians)) aggregates.Add(Aggregate.Median);
        if (aggregates.Count > 0) Take(Phrase("overall"));
        if (aggregates.Count > 0 && Take(Phrase("(?:combined|together)$"))) (spanned, _) = (false, joined.RemoveAll(_ => true)); // "for motor and home combined" is one number
        if (Take(Totals)) aggregates.Add(Aggregate.Total);
        foreach (var (words, field) in new[] { (Premium, Field.Premium), (Amount, Field.Amount), (Age, Field.Age) })
            Take(words, m =>
            {
                if (fields.Contains(field)) throw OneAtATime(); // "total claim amount and paid claim amount"
                _marks.Add(new(m.Index, null, field));
                fields.Add(field);
            });
        if (paidOut && !fields.Contains(Field.Amount)) fields.Add(Field.Amount);
        var expensive = Take(Expensive, m =>
        {
            var order = m.Groups["low"].Success ? Order.Low : Order.High;
            if (m.Groups["more"].Success && !compared && !which) throw new InvalidQuery("Verity can’t tell what to compare that with. Name both, such as “motor or home”, or ask for the average premium by region.");
            var ranked = which || _top is not null || sorted;
            if (ranked) Rank(order);
            if (ranked || compared) aggregates.Add(Aggregate.Average);
            if (!ranked && !compared || Regex.IsMatch(_all[(m.Index + m.Length)..], "^ (?:claim|policy)(?! type)(?!\\S)")) aggregates.Add(order == Order.High ? Aggregate.Largest : Aggregate.Smallest); // "the most expensive claim" is a single one
        });
        var extreme = false; // "highest" says how to order the groups, but not what of
        if (which || sorted || _by.Count > 0 && counts.Count == 0) Take(Most, m => Rank(m.Groups["low"].Success ? Order.Low : Order.High));
        Take(Extreme, m =>
        {
            var order = m.Groups["low"].Success ? Order.Low : Order.High;
            if ((which || _top is not null || sorted) && !extreme && m.Index > 0) // "Largest premium by region, top 3" is about the largest one in each region
            {
                Rank(order);
                extreme = true;
            }
            else aggregates.Add(order == Order.High ? Aggregate.Largest : Aggregate.Smallest);
        });
        if (_order == Order.None && (top || sorted && !sortedByName)) _order = Order.High;
        var nouns = new List<(int At, Entity Entity)>(_marks.Where(m => m.Entity is not null).Select(m => (m.At, m.Entity!.Value)));
        Take(Nouns, m => nouns.Add((m.Index, EntityOf(m))));
        nouns.Sort();
        _marks.AddRange(nouns.Select(n => new Mark(n.At, n.Entity)));
        _marks.AddRange(has.Select(h => new Mark(h.At, null)));

        // ---------- Every word must be accounted for ----------
        for (var i = 0; i < _starts.Count; i++)
        {
            var rest = _text.ToString(_starts[i], (i + 1 < _starts.Count ? _starts[i + 1] : _text.Length) - _starts[i]);
            foreach (var word in rest.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (word.Any(c => c != '_') && !Empty.Contains(word))
                    return Leftover(word, i);
        }

        // ---------- What is measured ----------
        if (aggregates.Contains(Aggregate.Total) && counts.Count > 0) aggregates.Remove(Aggregate.Total); // "how many in total"
        var measures = new List<Measure>();
        var why = "";
        var conditions = new List<(List<Filter> Conditions, List<Found> Others)>();
        Entity? noun = nouns.Count > 0 ? nouns[0].Entity : null;
        if (per is { } p)
        {
            if (share is not null || fields.Count > 0 || aggregates.Count > 0) throw OneAtATime();
            measures.Add(new Per(p.What, p.Of));
        }
        else if (share is { } s)
        {
            if (counts.Count > 0 || fields.Count > 0 || aggregates.Count > 0) throw OneAtATime();
        }
        else if (fields.Count > 0 || aggregates.Count > 0 && !(aggregates is [Aggregate.Total] && fields.Count == 0))
        {
            if (counts.Count > 0 || fields.Count > 1) throw OneAtATime();
            var field = fields.Count > 0 ? fields[0]
                : nouns.Any(n => n.Entity == Entity.Claims) ? Field.Amount
                : expensive ? Field.Premium
                : throw new InvalidQuery("Verity can’t tell which number you mean. Name it: premium, claim amount or age.");
            if (aggregates.Count == 0 && howMuch) aggregates.Add(Aggregate.Total);
            why = aggregates.Count > 1 ? "Verity works out one number at a time. Which do you want first?" : $"Which {Schema.Of(field).Label} do you mean?";
            if (aggregates.Count == 0) aggregates.AddRange(field == Field.Age ? [Aggregate.Average, Aggregate.Median] : [Aggregate.Average, Aggregate.Total, .. extreme ? [_order == Order.High ? Aggregate.Largest : Aggregate.Smallest] : Array.Empty<Aggregate>()]);
            measures.AddRange(aggregates.Distinct().Select(a => new Calculation(a, field)));
            if (OneRecord.IsMatch(_all) && _by.Count == 0 && aggregates is [Aggregate.Largest or Aggregate.Smallest])
                return Unclear($"Verity doesn’t show single policies or claims. It can show the {(aggregates[0] == Aggregate.Largest ? "highest" : "lowest")} {Schema.Of(field).Label}, or rank the policy types.",
                    [Meaning(measures[0], _filters, null, null), Meaning(new Calculation(Aggregate.Average, field), _filters, null, null, Field.Type) with { Order = aggregates[0] == Aggregate.Largest ? Order.High : Order.Low }]);
            if (fields.Count == 0 && AverageRecords.IsMatch(_all)) // "average claims by region"
            {
                why = "Do you mean the average claim amount or the number of claims?";
                measures.AddRange([new Count(Entity.Claims), new Per(Entity.Claims, Entity.Customers)]);
            }
            else if (field == Field.Amount && !paidOut && !_all.Contains("claim", StringComparison.Ordinal) && !_filters.Any(f => f.Filter is Is { Field: Field.Status }))
            {
                why = "Do you mean claims or premiums?";
                measures.AddRange(aggregates.Distinct().Select(a => new Calculation(a, Field.Premium)).ToList());
            }
            else if (field == Field.Amount && aggregates is [Aggregate.Total, ..] && AmountOfClaims.IsMatch(_all))
            {
                why = "Do you mean money, or how many claims there are?";
                measures.Add(new Count(Entity.Claims));
            }
        }
        else
        {
            var of = counts.Select(c => c.Of ?? nouns.Where(n => n.At > c.At).Select(n => (Entity?)n.Entity).FirstOrDefault()).Distinct().ToList();
            if (counts.Count > 1) throw OneAtATime();
            var named = of.Count == 1 && of[0] is not null ? of[0] : noun;
            var entity = named ?? _filters.Select(f => (Entity?)Schema.Owner(f.Filter)).Concat(_by.Where(g => common && g.Field is not null).Select(g => (Entity?)Schema.Of(g.Field!.Value).Entity)).Max()
                ?? throw new InvalidQuery("Verity can’t tell what to count. Name customers, policies or claims.");
            measures.Add(new Count(entity));
            if (money && entity == Entity.Customers) throw new InvalidQuery("Verity can’t tell which amount you mean. Name it: premium or claim amount.");
            if (counts.Count == 0 && (aggregates.Count > 0 || extreme || money || sized))
            {
                if (money) measures.Clear();
                why = money ? "Which amount do you mean?" : $"Do you mean the number of {Schema.Plural(entity)} or an amount?";
                if (entity == Entity.Claims) measures.AddRange([new Calculation(Aggregate.Total, Field.Amount), new Calculation(Aggregate.Average, Field.Amount)]);
                if (entity == Entity.Policies) measures.AddRange([new Calculation(Aggregate.Total, Field.Premium), new Calculation(Aggregate.Average, Field.Premium)]);
            }
            else if (counts.Count == 0 && sides.Count > 0 && !Nouns.IsMatch(_all) && !More.IsMatch(_all) && !broken && entity < Entity.Claims) // "how do North and South compare?"
            {
                why = "Which number should Verity compare?";
                measures = [new Count(Entity.Claims), new Calculation(Aggregate.Average, Field.Amount), new Count(Entity.Policies), new Calculation(Aggregate.Average, Field.Premium)];
            }
            else if (common && !often && counts.Count == 0 && named is { } holder && holder == Entity.Customers && _by.Where(g => g.Field is not null).Select(g => Schema.Of(g.Field!.Value).Entity).DefaultIfEmpty().Max() is > Entity.Customers and var held) // "the most common policy type among women"
            {
                why = $"One customer can have several {Schema.Plural(held)}. Do you mean the most {Schema.Plural(held)}, or the most customers?";
                measures = [new Count(held), new Count(Entity.Customers)];
            }
            else if (often && entity > Entity.Customers)
            {
                why = $"Do you mean the most {Schema.Plural(entity)} altogether, or for each customer? A larger group has more of them.";
                measures.Add(new Per(entity, Entity.Customers));
            }
            else if (named is null && which && entity == Entity.Claims && _filters.Any(f => f.Filter is Is { Field: Field.Status }))
            {
                why = "Do you mean the number of those claims, or their share of all claims in each group?";
                share = (0, false, false);
            }
            else if (listing && counts.Count == 0 && _by.Count == 0)
                return new(null, "Verity answers about groups, not about single customers, policies or claims. It can count them.", [Valid(new(new Count(entity), [], [])) ?? Examples[1]], Why: Why.Records);
        }
        Mark? About(int at) => _marks.Where(m => m.At < at).MaxBy(m => m.At);
        // "customers with a claim and no policy": the second is about the customers too, not about the claim
        Entity? Owner(int at) => About(at) is { } mark && has.Any(h => h.At == mark.At) && Joined.IsMatch(_all[at..]) ? Owner(mark.At) : About(at)?.Entity;
        foreach (var (at, found) in has) _filters.Add(new(at, found));
        foreach (var (at, limit) in numbers)
        {
            var field = About(at) switch
            {
                { Entity: Entity.Customers } => Field.Age,
                { Entity: Entity.Policies } => Field.Premium,
                { Entity: Entity.Claims } => Field.Amount,
                { Field: { } f } when aggregates.Count == 0 && per is null => f,
                _ => throw new InvalidQuery("Verity can’t tell which number that limit is about. Write it with its name, such as “with premium over 500” or “with customer age over 60”."),
            };
            if (field != Field.Age && (IsYear(limit.Value) || limit.To is { } to && IsYear(to))) throw new InvalidQuery(YearOrAmount);
            _filters.Add(new(at, limit with { Field = field }));
        }

        if (share is { } wanted)
        {
            var of = wanted.Rate || wanted.End == 0 ? Entity.Claims : nouns.Where(n => n.At >= wanted.End).Select(n => (Entity?)n.Entity).FirstOrDefault() ?? throw new InvalidQuery("Say what you want the share of: customers, policies or claims.");
            AddShares(of, wanted, nouns.FirstOrDefault(n => n.At >= wanted.End).At, measures, conditions, ref why);
        }
        var first = measures[0];
        var deepest = first is Per { What: var what } ? what : first.Of;

        // ---------- What each limit and each verb is about ----------
        foreach (Match m in TwoThings.Matches(_all))
        {
            if (m.Value.Contains(" , ", StringComparison.Ordinal) && sides.Any(s => s.First == m.Groups["b"].Index)) continue; // "who has more claims, men or women"
            if (Regex.IsMatch(m.Groups["b"].Value, $"^(?:{Women}|{Men})$") && Regex.IsMatch(m.Groups["before"].Value, $"^(?:{Women}|{Men}|other)$")) continue; // "men and women", "other than women"
            if (EntityOf(m.Groups["b"].Value) is var second && second != first.Of && !(second > Entity.Customers && Regex.IsMatch(m.Groups["before"].Value, $"^(?:{Types})$") || second == Entity.Claims && Regex.IsMatch(m.Groups["before"].Value, $"^(?:{Statuses})$")) && !Having.Matches(_all).Any(x => x.Index < m.Index + m.Length && m.Index < x.Index + x.Length))
                throw OneAtATime();
            if (sides.Count == 0 && EntityOf(m.Groups["b"].Value) == first.Of && nouns.Any(n => n.At <= m.Index && n.Entity == first.Of) && !Having.Matches(_all).Any(x => x.Index < m.Index + m.Length && m.Index < x.Index + x.Length))
                throw OneAtATime(); // "policies and active policies"
        }
        if (nouns.Any(n => n.Entity > deepest))
        {
            var lower = nouns.Max(n => n.Entity);
            if (covers.Count > 0) throw new InvalidQuery("Verity can’t work out who has an active or expired policy, only how many of those policies there are. Ask about the policies.");
            if (waiting.Count > 0) throw new InvalidQuery("Say when, such as “in 2025” or “by year”.");
            if (first is Share) throw new InvalidQuery($"Verity can’t tell how the {Schema.Plural(lower)} belong to that share. Write “share of customers with a policy that have a claim”, for example.");
            if (first.Of == Entity.Customers && SeveralTypes.IsMatch(_all)) throw new InvalidQuery("Verity can’t tell whether you mean both types or either of them. For both, write “with a motor policy and a home policy”.");
            var having = Meaning(first, [.. _filters, new(0, new Has(lower, 1, null, []))], DateOf(first.Of), null);
            return Unclear($"One {Schema.Singular(first.Of)} can have several {Schema.Plural(lower)}, so Verity can’t tell what to count. Which do you want?", [having, Meaning(new Count(first.Of), _filters, DateOf(first.Of), null), Meaning(new Count(lower), _filters, DateOf(lower), null), Meaning(new Per(lower, first.Of), _filters, DateOf(lower), null)]);
        }
        foreach (var (at, found) in has)
            if (Owner(at) != first.Of && !(Written() is >= 0 and var part && at >= part)) throw new InvalidQuery($"Verity can’t tell whose {Schema.Plural(found.Entity)} you mean. Ask about customers or policies that have them.");
        foreach (var (at, field) in verbs)
            if (About(at)?.Entity is { } subject && subject != Schema.Of(field).Entity || About(at) is null && first.Of != Schema.Of(field).Entity || About(at) is { Entity: null, Field: null })
                throw new InvalidQuery("Customers join, and policies start and end. Verity can’t tell which of these you mean.");
        foreach (var (at, named) in covers)
            if (!named && About(at)?.Entity != Entity.Policies && nouns.FirstOrDefault(n => n.At > at) is not { At: > 0, Entity: Entity.Policies })
                throw new InvalidQuery("Only a policy can be active or expired. Ask about policies.");

        // ---------- When ----------
        var stated = _periods.Where(x => x.Field is not null).Select(x => x.Field!.Value).Concat(waiting).Concat(_by.Where(g => g.Field is { } f && Schema.Of(f).Kind == FieldKind.Date).Select(g => g.Field!.Value))
            .Where(f => Schema.Of(f).Entity == deepest).Distinct().ToList();
        var open = _by.Any(g => g.Field is null) || _periods.Any(x => x.Field is null);
        if (!open && waiting.Any(w => (isNew || w != Field.JoinDate) && _periods.All(x => x.Field != w)) && !_by.Any(g => g.Field is { } f && waiting.Contains(f)) && !overTime)
            throw new InvalidQuery("Say when, such as “in 2025” or “by year”.");
        if (isNew && waiting.Any(w => Schema.Of(w).Entity != deepest)) throw new InvalidQuery("Verity can’t tell when these were new. Ask about the new customers or policies on their own.");
        if (waiting.Contains(Field.JoinDate) && _periods.Count == 0 && !_by.Any(g => g.Grain is not null) && (fields.Contains(Field.Age) || _filters.Any(f => f.Filter is Number { Field: Field.Age })))
            throw new InvalidQuery("The loaded data has the age of a customer, but not how old they were when they joined.");
        if (open && has.Count > 0 && _periods.Any(x => x.Field is null))
            throw new InvalidQuery($"Verity can’t tell whether that time is about the {Schema.Plural(first.Of)} or about what they have. Ask about one of them.");
        if (open && stated.Count > 1) throw new InvalidQuery("Verity can’t tell which date you mean. Ask about one of them at a time.");
        if (covers.Count > 0 && _by.Any(g => g.Field is null)) throw new InvalidQuery("Verity can’t work out how many policies were active in each of several periods. Ask for one at a time, such as “policies active in 2024”.");
        List<Field?> dates = !open ? [null]
            : deepest == Entity.Claims ? [Field.ClaimDate]
            : stated.Count == 1 ? [stated[0]]
            : deepest == Entity.Customers ? [Field.JoinDate]
            : [Field.StartDate, Field.EndDate, .. _by.All(g => g.Field is not null) && _periods.All(x => x is { From: not null, Before: not null }) ? new Field?[] { null } : []];
        List<Grain?> steps = [null];
        if (overTime && !_by.Any(g => g.Grain is not null))
        {
            why = "Over what steps of time?";
            steps = [Grain.Year, Grain.Quarter, Grain.Month];
            dates.RemoveAll(d => d is null && dates.Count > 1); // being active is no day, so it can't be counted in steps
            if (dates is [null]) dates = [stated.Count == 1 ? stated[0] : deepest switch { Entity.Claims => Field.ClaimDate, Entity.Policies => Field.StartDate, _ => Field.JoinDate }];
        }
        if (dates.Count > 1) why = "A policy starts, ends, and is active in between. Which do you mean?";
        if (deepest == Entity.Customers && open && stated.Count == 0)
            (dates, why) = ([Field.JoinDate], "The only date of a customer is the day they joined. Is that what you mean?");
        var asking = deepest == Entity.Customers && open && stated.Count == 0;
        // "claims in 2027" before 2027: a forecast, or what is loaded with such a date? "with claim date in 2027" says which.
        if (will && !(recorded && PolicyEnds.IsMatch(_all)) || _periods.Any(x => x.From > _today && (x.Field is null ? dates[0] is not (null or Field.EndDate) : verbs.Any(v => v.At == x.At && v.Field == Field.JoinDate))))
        {
            asking = true;
            if (dates.Count == 1 && steps.Count == 1 && measures.Count == 1) why = "Verity doesn’t forecast. It can show what the loaded data already holds for that. Is that what you mean?";
        }

        // ---------- Every meaning that fits ----------
        if (broken && _by.Count == 0) return Unclear("What should it be split by?", [.. new[] { Field.Region, Field.AgeGroup, Field.Gender }.Select(f => Meaning(first, _filters, dates[0], null, f))]);
        var readings = new List<AskQuery>();
        foreach (var date in dates)
            foreach (var step in steps)
                for (var i = 0; i < measures.Count; i++)
                    readings.Add(Meaning(measures[i], measures[i] is Share && conditions.Count > 0 ? conditions[i - (measures.Count - conditions.Count)].Others : _filters, date, step));
        if (readings is [{ Measure: not (Count or Calculation { Aggregate: Aggregate.Total }), By.Count: < 2 } single] && !asking)
        {
            List<AskQuery> apart = [];
            foreach (var field in joined.Where(f => single.By.All(g => g.Field != f)))
                apart.Add(single.Measure is Share part && part.Conditions.OfType<Is>().Any(c => c.Field == field)
                    ? single with { Measure = new Split(part.Of), By = [.. single.By, new(field)] } // "what percentage is motor and home"
                    : single with { By = [.. single.By, new(field)] });
            if (spanned && single.By.All(g => g.Grain is null) && single.Where.OfType<During>().FirstOrDefault() is { } both) apart.Add(single with { By = [.. single.By, new(both.Field, grain)] });
            if (apart.Any(a => Valid(a) is not null)) return Unclear("Do you mean each of them on its own, or all of them together?", [.. apart, single]);
        }
        if (readings.Count == 1 && !asking) return new(Schema.Validate(readings[0]));
        return Unclear(why, readings);
    }

    private AskQuery Meaning(Measure measure, List<Found> filters, Field? date, Grain? step, Field? split = null)
    {
        List<Group> by = [.. _by.Select(g => new Group(g.Field ?? date!.Value, g.Grain))];
        if (step is not null) by.Add(new(date!.Value, step));
        if (split is { } field) by.Add(new(field));
        List<Filter> where = [.. filters.Select(f => f.Filter), .. _periods.Where(x => measure is not Share s || !s.Conditions.OfType<During>().Any(d => d.Field == x.Field && d.From == x.From && d.Before == x.Before))
            .Select(x => x.Field is null && date is null ? (Filter)new Cover(x.From!.Value, x.Before!.Value) : new During(x.Field ?? date!.Value, x.From, x.Before))];
        return new(measure, [.. by.Distinct()], [.. where.OrderBy(f => f switch { Has => -1, Is x => (int)x.Field, Number x => (int)x.Field, During x => (int)x.Field, Cover { Expired: true } => 98, _ => 99 })], _order, _top);
    }

    public static AskQuery? Valid(AskQuery query)
    {
        try { return Schema.Validate(query); }
        catch (InvalidQuery) { return null; }
    }

    private static Reading Unclear(string message, List<AskQuery> readings)
    {
        var choices = readings.Select(Valid).OfType<AskQuery>().DistinctBy(Schema.Write).Take(4).ToList();
        if (choices.Count == 0) Schema.Validate(readings[0]); // throws, with the reason
        return new(null, message, choices, true);
    }

    /// <summary>What to say about a word that no rule took. It is only repeated if it is an ordinary one, as any other could be a name.</summary>
    private Reading Leftover(string word, int at)
    {
        // AskWording may have moved it, so count in the words as they were asked.
        bool Holds(string words) => words.Split(' ').Contains(word);
        var nth = _all[.._starts[at]].Split(' ').Count(w => w == word);
        var places = Enumerable.Range(0, _words.Length).Where(i => Holds(_words[i])).ToList();
        // A word that AskWording wrote itself says nothing to the person; one of their own may.
        if (_words.SelectMany(w => w.Split(' ')).Where(w => places.Count == 0 || w == word).Select(AskWording.Reason).FirstOrDefault(r => r is not null) is var (why, reason)) return new(null, reason, Examples, Why: why);
        var where = places.Count == 0 ? "part" : $"word {places[Math.Min(nth, places.Count - 1)] + 1}";
        var slips = _words.SelectMany(w => w.Split(' ')).Distinct().Select(w => (Word: w, Meant: AskWording.Meant(w))).Where(s => s.Meant is not null).ToList();
        if (slips.Count > 0)
        {
            var meant = string.Join(" and ", slips.Select(s => $"“{s.Meant}”"));
            if (Read(string.Join(' ', _words.Select(w => string.Join(' ', w.Split(' ').Select(one => slips.FirstOrDefault(s => s.Word == one).Meant ?? one)))), _today) is { Query: { } query })
                return new(null, slips.Count == 1 ? $"Verity doesn’t know {where}, but it looks like {meant}. Is this what you mean?" : $"Verity doesn’t know some of the words, but they look like {meant}. Is this what you mean?", [query], true);
            if (slips.Exists(s => s.Word == word)) return new(null, $"Verity doesn’t know {where}. If you mean “{AskWording.Meant(word)}”, change it and ask again.", Examples, Why: Why.Word);
        }
        return new(null, $"Verity doesn’t understand {where} of that question{(places.Count > 0 && AskGate.Knows(word) ? $" (“{word}”)" : "")}, so it didn’t guess. It can count customers, policies and claims, and work out averages, totals and shares.", Examples, Why: Why.Word);
    }

    private static InvalidQuery OneAtATime() => new("Verity works out one number at a time. Ask for each of them on its own.", Why.Several);

    /// <summary>
    /// Which part of the sentence is the share, and which only says "of what". "What share of motor claims was rejected": what follows
    /// the verb is the share. Where that isn't clear, every way to read it becomes a choice.
    /// </summary>
    private void AddShares(Entity of, (int End, bool All, bool Rate) share, int noun, List<Measure> measures, List<(List<Filter>, List<Found>)> conditions, ref string why)
    {
        void Add(IEnumerable<Found> part)
        {
            var chosen = part.ToList();
            measures.Add(new Share(of, [.. chosen.Select(f => f.Filter)]));
            conditions.Add(([], [.. _filters.Except(chosen)]));
        }
        if (share.Rate) { Add([new(0, new Is(Field.Status, ["rejected"]))]); return; }
        if (share.End == 0) { Add(_filters.Where(f => f.Filter is Is { Field: Field.Status })); return; }

        List<Found> all = [.. _filters.Concat(_periods.Where(x => x.Field is not null).Select(x => new Found(x.At, new During(x.Field!.Value, x.From, x.Before)))).OrderBy(f => f.At)];
        var written = Written();
        if (written >= 0) { Add(all.Where(f => f.At >= written)); return; }
        bool Clause(int at) => _all[..at].TrimEnd().Split(' ')[^1] is "that" or "who" or "which";
        var verb = Verbs.Matches(_all).Select(m => m.Index).Concat(_periods.Where(x => x.Field is not null).Select(x => x.At)).Where(at => at > noun && !Clause(at)).DefaultIfEmpty(int.MaxValue).Min();
        if (share.All && !Verbs.Matches(_all).Any(m => m.Index > noun && !Clause(m.Index))) { measures.Add(new Split(of)); return; }
        var before = all.Where(f => f.At < noun).ToList();
        var part = verb < int.MaxValue ? all.Where(f => f.At >= verb).ToList() : before.Count > 0 ? before : all;
        if (part.Count == 0 && (verb < int.MaxValue || _by.Count == 0)) throw new InvalidQuery("Say which part you want the share of, such as “share of claims that have claim status rejected”.");
        why = "A share needs a part and a whole. Which do you mean?";
        if (verb == int.MaxValue && _by.Count > 0) measures.Add(new Split(of)); // "percentage of rejected claims by region"
        if (part.Count == 0) return;
        if (part.Count == 1) Add(part);
        else foreach (var one in part) Add([one]);
        if (part.Count > 1) Add(part);
        else if (verb == int.MaxValue && all.Count > 1) Add(all);
        if (verb == int.MaxValue && before.Count > 0 && all.Count > before.Count) Add(all.Except(before)); // "share of rejected claims that are motor"
    }

    /// <summary>Where the part begins in Schema.Write's own wording: "Share of claims with ... that have ...".</summary>
    private int Written() => _all.StartsWith("share of ", StringComparison.Ordinal) ? _all.LastIndexOf(" that have ", StringComparison.Ordinal) : -1;

    // ---------- Small readers ----------
    /// <summary>Two different orders in one question can't both be meant.</summary>
    private void Rank(Order order) => _order = _order == Order.None || _order == order ? order : throw new InvalidQuery("Verity can’t tell whether you want the highest or the lowest. Ask for one of them.");

    private static Field DateOf(Entity entity) => entity switch { Entity.Customers => Field.JoinDate, Entity.Policies => Field.StartDate, _ => Field.ClaimDate };

    private bool Take(Regex words, Action<Match>? use = null)
    {
        var matches = words.Matches(_text.ToString());
        foreach (Match m in matches)
        {
            use?.Invoke(m);
            for (var i = m.Index; i < m.Index + m.Length; i++) _text[i] = '_';
        }
        return matches.Count > 0;
    }

    private static Entity EntityOf(Match m) => m.Groups["claim"].Success ? Entity.Claims : m.Groups["policy"].Success ? Entity.Policies : Entity.Customers;
    private static Entity EntityOf(string word) => word.StartsWith("claim", StringComparison.Ordinal) ? Entity.Claims : word.StartsWith("polic", StringComparison.Ordinal) ? Entity.Policies : Entity.Customers;

    internal static string ValueOf(string words)
    {
        foreach (var word in words.Split(' '))
            switch (word)
            {
                case "north" or "south" or "east" or "west" or "central": return $"{char.ToUpperInvariant(word[0])}{word[1..]}";
                case "women" or "woman" or "female" or "females": return "female";
                case "men" or "man" or "male" or "males": return "male";
                case "health" or "medical": return "health";
                case "motor" or "car" or "auto": return "motor";
                case "home" or "house": return "home";
                case "pending" or "undecided" or "awaiting" or "waiting": return "pending";
                case "rejected" or "denied" or "declined": return "rejected";
                case "life" or "paid" or "approved" or "other": return word;
            }
        throw new InvalidQuery("Verity doesn’t have that category.");
    }

    private static Field DateField(string words) => words[0] switch { 'c' => Field.ClaimDate, 'j' => Field.JoinDate, 's' when words.StartsWith("sign", StringComparison.Ordinal) => Field.JoinDate, 's' or 'b' => Field.StartDate, _ => Field.EndDate };

    private static int Whole(string digits) => int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n < 1_000_000 ? n : throw new InvalidQuery("That number is too large.");
    private static decimal Amounts(string digits) => decimal.TryParse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) ? n : throw new InvalidQuery("That number is too large.");

    private static Number ReadBound(Match m, Field field) => new(field,
        m.Groups["to"].Success ? Verity.Api.Application.Compare.Between
        : m.Groups["over"].Success ? Verity.Api.Application.Compare.Over
        : m.Groups["under"].Success ? Verity.Api.Application.Compare.Under
        : m.Groups["least"].Success ? Verity.Api.Application.Compare.AtLeast
        : m.Groups["most"].Success ? Verity.Api.Application.Compare.AtMost
        : Verity.Api.Application.Compare.Exactly, Amounts(m.Groups["n"].Value), m.Groups["to"].Success ? Amounts(m.Groups["to"].Value) : null);

    private static Has ReadHas(Match m)
    {
        int? Of(string name) => m.Groups[name].Success ? Whole(m.Groups[name].Value) : null;
        var (min, max) = m.Groups["no"].Success ? (0, 0)
            : Of("eq") is { } equal ? (equal, equal)
            : Of("gt") is { } over ? (over + 1, null)
            : Of("lt") is { } under ? (0, under - 1)
            : (Of("ge") ?? (m.Groups["le"].Success ? 0 : 1), Of("le"));
        return new(EntityOf(m), min, max, [.. $"{m.Groups["words"].Value} {m.Groups["after"].Value}".Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(ValueOf).Distinct().Select(v => new Is(Schema.Of(Field.Type).Values.Contains(v) ? Field.Type : Field.Status, [v]))]);
    }

    private void AddGroups(Match m)
    {
        _marks.Add(new(m.Index, null)); // "regions with ...": what follows may be about the group, which Verity can't check
        foreach (Match d in Groupings.Matches(m.Groups["dims"].Value))
        {
            var words = d.Value;
            Grain? grain = words.Contains("year", StringComparison.Ordinal) || words == "annually" ? Grain.Year : words.Contains("quarter", StringComparison.Ordinal) ? Grain.Quarter : words.Contains("month", StringComparison.Ordinal) ? Grain.Month : null;
            (Field?, Grain?) group = grain is not null ? (words.Contains(' ') ? DateField(words) : null, grain)
                : (words.Contains("age", StringComparison.Ordinal) ? Field.AgeGroup
                : words.Contains("status", StringComparison.Ordinal) ? Field.Status
                : words.Contains("type", StringComparison.Ordinal) || words.Contains("kind", StringComparison.Ordinal) ? Field.Type
                : words[0] is 'r' or 'a' ? Field.Region : Field.Gender, null);
            if (!_by.Contains(group)) _by.Add(group);
        }
    }
    private static readonly Regex Groupings = Phrase($"{Grouping}|monthly|quarterly|yearly|annually");

    private (DateOnly From, DateOnly Before) Range(Match m)
    {
        var (from, before, _) = ReadPoint(m.Groups["a"].Value, _today);
        return (from, m.Groups["b"].Success ? ReadPoint(m.Groups["b"].Value, _today).Before : before);
    }

    internal static (DateOnly From, DateOnly Before, Grain Grain) ReadPoint(string words, DateOnly today)
    {
        var year = Regex.Match(words, Y) is { Success: true } y ? Whole(y.Value) : 0;
        if (year == 0)
        {
            var back = words[0] switch { 'l' => 1, 'n' => -1, _ => 0 };
            if (words.EndsWith("year", StringComparison.Ordinal)) return Span(new(today.Year - back, 1, 1), Grain.Year);
            if (words.EndsWith("quarter", StringComparison.Ordinal)) return Span(new DateOnly(today.Year, (today.Month - 1) / 3 * 3 + 1, 1).AddMonths(-3 * back), Grain.Quarter);
            return Span(new DateOnly(today.Year, today.Month, 1).AddMonths(-back), Grain.Month);
        }
        if (words.Length == 4) return Span(new(year, 1, 1), Grain.Year);
        if (words[4] == '-') return Span(new(year, Whole(words[5..]), 1), Grain.Month);
        var quarter = words[0] == 'q' ? words[1] - '0' : words.Contains("quarter", StringComparison.Ordinal) ? words[..2] switch { "fi" => 1, "se" => 2, "th" => 3, _ => 4 } : 0;
        if (quarter > 0) return Span(new(year, quarter * 3 - 2, 1), Grain.Quarter);
        return Span(new(year, "janfebmaraprmayjunjulaugsepoctnovdec".IndexOf(words[..3], StringComparison.Ordinal) / 3 + 1, 1), Grain.Month);
    }

    private static (DateOnly, DateOnly, Grain) Span(DateOnly from, Grain grain) => (from, from.AddMonths(grain switch { Grain.Year => 12, Grain.Quarter => 3, _ => 1 }), grain);
}
