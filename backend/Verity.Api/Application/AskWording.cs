using System.Text.RegularExpressions;
using static Verity.Api.Application.AskReader;

namespace Verity.Api.Application;

/// <summary>
/// The first stage of reading: the many ways to say something in English become the one way <see cref="AskReader"/> knows. A rule looks at
/// what a word does in its place, not only at the word: "among the regions" makes groups, "among health policies" sets a limit, and
/// an "among" that does neither stays as it is, so the question is refused.
///
/// Precedence: the rules run once each, from top to bottom, and each sees what those above it wrote. Synonyms come first, then numbers
/// and time, then what connects them. A rule may only replace words by others with the same meaning. If a word can mean two things
/// it belongs in <see cref="Unclear"/>, never here.
/// </summary>
public static class AskWording
{
    private const string V = $"(?:{Regions}|{Women}|{Men}|{Types}|{Statuses})", The = "(?:(?:the|our|your|all|those|these|different|various|individual|respective|single|of) )*";
    private const string Inside = "among|amongst|across|within|throughout|inside", Among = $"(?:{Inside}|between)", Rate = "(?:share|percentage|percent|proportion|fraction)";
    private const string Holding = @"(?<!(?<!\S)(?:have|has|had|having|with|holds?|holding|owns?|owning) (?:.* )?)"; // not after "customers who have ..."
    private const string Decades = "teens twenties thirties forties fifties sixties seventies eighties";

    private const string Chat = "(?:hey|hi|hello|so|ok|okay|well|and|now|please|roughly|approximately|(?:do you have )?any idea|do you (?:happen to )?know|i wonder|quick (?:1|question)|just|,)";

    private static readonly (Regex Words, MatchEvaluator Instead)[] Rules =
    [
        // ---------- Everyday talk ----------
        To($"^{Chat}(?: {Chat})*(?= \\S+ \\S)", ""),
        To("gimme", "give me"),
        To("(?:pls|plz|thx|cheers)$", ""),
        To("(?<=how many |number of )(?:folks|insureds|insured (?:people|persons|customers))", "customers"),
        To($"(?<=(?:{Customers}|{Women}|{Men}) )(?:are|were) (?:insured )?with us", ""),
        To($"(?<d>{Dimension})'s got", "${d} has"),
        To($"(?:have we|we have|we've|do we have) got", "do we have"),
        To($"(?:can|could|would) you (?=(?:break|split|show|give|tell|list|compare|count)(?!\\S))", ""),
        To($"(?:break|split) (?:the |our |all )?(?<r>{Records}) down by", "${r} by"),
        To("did we (?:turn down|reject|refuse|decline|deny)", "were rejected"),
        To("did we approve", "were approved"),
        To($"(?<=how many (?:{Customers}|{Women}|{Men}) )(?:do|did) we (?:cover|insure)", ""),
        To("how much money(?= did we )", "how much"),
        To($"what (?:do|does|did) (?:an? )?(?:{Customers}|we|you) pay on average for (?:an? )?(?<t>{Types})(?: insurance)?(?: (?:policy|policies))?", "average premium for ${t} policies"),
        To($"(?:take|look at) the (?<d>{Dimension}) with the (?<m>most|fewest) (?<r>{Records})(?: ,)?(?= (?:and )?what is its)", "which ${d} has the ${m} ${r} , and"),
        To("(?:the )?number and (?:the )?(?<a>total|average|median) amount of claims", "the number of claims and the ${a} claim amount"),
        // ---------- Words of insurers ----------
        To("contracts?", "policies"),
        To($"(?<=(?:with|have|has|by) (?:an? )?)(?<t>{Types}) cover", "${t} policies"),
        To("claims? severity", "claim amount"),
        To("claims? frequency per", "claims per"),
        To("(?<a>total|average|median) (?:sum|amount|value) claimed", "${a} claim amount"),

        // ---------- Other words for the same thing ----------
        To($"(?:policyholder|policy holder|member|customer|client|claimant)s?(?= {Category}(?!\\S))", "customer"),
        To($"(?:(?<t>{Types})(?: insurance)? )?(?:policyholders?|policy holders?)(?<w> with|(?<=how many \\S+(?: \\S+)?) have)?", m => $"customers with a {(m.Groups["t"].Success ? m.Groups["t"].Value + " " : "")}policy{(m.Groups["w"].Success ? " and with" : "")}"),
        To("claimants?(?<w> with)?", m => $"customers with a claim{(m.Groups["w"].Success ? " and with" : "")}"),
        To("(?:individual|member)(?<s>s?)", "customer${s}"),
        To("(?<r>north|south|east|west)ern", "${r}"),
        To("(?:locations?|territory|territories)", "region"),
        To("age (?:brackets?|category|categories|class(?:es)?|cohorts?)", "age group"),
        To("(?:policy|insurance|product|cover) (?:category|categories|class(?:es)?|lines?|products?)|lines? of (?:insurance|business)", "policy type"),
        To("(?:vehicle|automobile)(?= (?:insurance|policy|policies|claims?)(?!\\S))", "motor"),
        To("turned down|refused", "rejected"),
        To("(?:denial|refusal|decline|declined|rejected) rate|rate of (?:rejection|rejections|denial|refusal)", "rejection rate"),
        // Says outright that the loaded data is meant, so a later year is no forecast.
        To("claims (?:(?:are|were) )?already (?:recorded|loaded|registered)(?= in )", "claims with claim date"),
        To($"(?<=(?<!\\S)claims? (?:\\S+ )*?)(?:reported|recorded|registered|lodged|raised)", "filed"),
        To($"(?<v>{V}) ones", "${v}"),
        To($"(?<v>{Types}) (?:category|categories|types?|class)", "${v}"),
        To("portion(?= of )", "share"),
        To("(?<=(?:claims|policies|customers) )(?:figures|statistics|stats|numbers|totals)(?= (?:by|per|for|in|across) )", ""),
        To("how (?:big|large|high|low|small)(?= (?:is|are|was|were) (?:the |our )?(?:average|avg|mean|median|total|typical)(?!\\S))", "what"),
        To("(?:in|from|within|across) (?:the|our|your|this|my) (?:whole |entire )?(?:system|database|dataset|records|books|portfolio)", ""),
        // A premium is the price for one year, so "annual premium" is the premium. "Monthly premium" isn't: see Unclear.
        To($"(?:annual|yearly|annuali[sz]ed)(?= (?:(?:insurance|policy|{Types}) )*(?:premiums?|prices?|costs?)(?!\\S))", ""),
        To("(?<=(?:average|mean|median) (?:\\S+ )*?premiums? )per policy(?! (?:types?|kinds?)(?!\\S))", ""),
        To("(?:typical|usual|normal)(?= (?:\\S+ )*?(?:premiums?|amounts?|ages?|cost|price)(?!\\S))", "average and median"),
        To("in all(?=$| ,)|altogether|all together", "overall"),

        // ---------- Numbers ----------
        To("(?:more|greater|larger|higher) than or equal to|(?:no|not) (?:less|fewer|lower|smaller|younger) than|(?:a )?minimum of(?= \\d)", "at least"),
        To("(?:less|fewer|smaller|lower) than or equal to|(?:no|not) (?:higher|greater|larger|older) than|(?:a )?maximum of(?= \\d)", "at most"),
        To("in excess of|upwards of", "over"),
        To("not (?:over|above)(?= \\d)", "at most"),
        To("not (?:under|below)(?= \\d)", "at least"),
        To("(?<=\\d )but(?= (?:over|above|under|below|at least|at most|more|less) )", "and"),
        To("(?<n>\\d+)(?:\\+| and up(?:wards)?)", "${n} or more"),
        To("between (?:the )?ages(?: of)?", "aged between"),
        To("(?:in )?(?:the )?(?<n>\\d+-\\d+) age (?:group|range|band)|(?:in )?(?:the )?age (?:group|range|band) (?:of )?(?<n>\\d+-\\d+)", "aged ${n}"),
        To($"in their (?<d>{Decades.Replace(' ', '|')})", m => (Array.IndexOf(Decades.Split(' '), m.Groups["d"].Value) + 1) * 10 is var from && from == 10 ? "aged 13 to 19" : $"aged {from} to {from + 9}"),
        To($"(?:only|just) (?<n>\\d+)(?= (?:(?:{Types}|{Statuses}) )*{Records}(?!\\S))", "exactly ${n}"),

        // ---------- Time ----------
        To($"(?<!(?:start|end|join|claim) )(?:the )?(?:calendar )?year(?: of)?(?= {Y}(?!\\S))|the month of(?= (?:{Months}))", ""),
        To("(?:the )?year to date", "this year"),
        To("(?:the )?current (?<t>year|quarter|month)", "this ${t}"),
        To("(?:the )?(?:previous|preceding) (?<t>year|quarter|month)", "last ${t}"),
        To("the past (?<t>year|quarter|month)", "the last ${t}"),
        To("(?:prior to|earlier than)", "before"),
        To($"(?<a>{Months}) (?<to>and|or|to|through|until|till) (?<b>{Months}) (?<y>{Y})", "${a} ${y} ${to} ${b} ${y}"),
        To($"(?:in |during |for )?(?:the )?(?:(?<one>first)|second|last) half of (?<y>{Y})", m => m.Groups["one"].Success ? $"from january {m.Groups["y"].Value} to june {m.Groups["y"].Value}" : $"from july {m.Groups["y"].Value} to december {m.Groups["y"].Value}"),
        To($"(?:throughout|within|across)(?: the whole of| all of)?(?= {Point}(?!\\S))", "in"),

        // ---------- Leaving out, and only ----------
        To("leaving out|leave out|ignoring|omitting|disregarding|(?:not|without) counting", "excluding"),
        To("(?:but|and) not", "not"),
        To($"{Holding}(?:only|just|solely|exclusively)(?! (?:have|has|had|holds?|owns?|\\d))", ""),
        To($"{Holding}(?:either|(?<!(?:is|are|was|were|be|been) )both)(?= (?:(?:in|from|for) )?(?:the )?{V} (?:and|or) )", ""),

        // ---------- What belongs to what ----------
        To($"(?:(?<=^(?:how many|number of) )(?<t>{Types})(?: insurance)?|(?<t>{Types}) insurance) (?:customers|clients)", "customers with a ${t} policy"),
        To("(?:generate|attract|produce|experience|contribute|yield|receive|incur)(?:s|d|ed)?|account(?:s|ed)? for", "has"),
        To("(?:hold|own|buy|make|file)s?(?= (?:the )?(?:most|fewest|least|more|fewer) \\S)", "has"),
        To("(?:hold|own)(?= (?:in|from|for|with|by|since|before|after)(?!\\S)|$)", "have"),
        To($"(?<=^how many (?:{Records}|{Women}|{Men}) )(?<group>(?:in|from|for|within) (?:each|every) {Dimension}) (?<rest>(?!and |, |by ).+)", "${rest} ${group}"),
        To("(?<=(?:claims?|filed|made|submitted) )against", "for"),
        To($"(?:held|owned|taken out|purchased) by(?= {The}(?:{V}|{Records}|new)(?!\\S))|(?:that )?(?:belong|belongs|belonging) to", "of"),
        To("(?:is |are )?(?:associated|linked|connected|related|attributed|attributable) (?:with|to)", "for"),
        To("(?:relates?|relating) to", "for"),
        To($"(?:do|does|did) (?:(?:the|our|your) )?(?<who>{Customers}|{Women}|{Men}) (?:buy|have|hold|own|choose|take) (?:the )?most(?= [,]|$)", "is the most common for ${who}"),
        To("buy|buys", "have"),

        To("claims count", "claim count"),
        To("month (?:by|after|on|over) (?<t>month)|quarter (?:by|after|on|over) (?<t>quarter)|year (?:by|after|on|over) (?<t>year)", "by ${t}"),

        To($"^(?:{Among}|of|out of) {The}(?<d>{Dimension}) , which(?: ones?)?", "which ${d}"),

        // ---------- Groups: "among the regions", "vary by age group", "region-wise" ----------
        To($"(?<d>{Dimension})(?:-| )wise", "by ${d}"),
        To("(?:according to|depending on|based on|in terms of|(?:vary|varies|varied|differs?) with)", "by"),
        To("(?:each|every) (?:different|single|individual)", "each"),
        To($"(?:var(?:y|ies|ied)|differs?)(?= (?:{Among}|by|with|per|for|from) )", ""),
        To($"(?:by the|{Among}|(?<=(?:spread|distributed|divided|split|group|grouped|broken down|break down) (?:\\S+ )*?)(?:over|into)|(?:in|for)(?= (?:all(?: the)?|(?:the )?(?:different|various)) )) (?:each |every )?{The}(?:each |every )?(?<d>{Dimension})(?! (?:{V}|\\d)(?!\\S))", "by ${d}"),

        // ---------- Comparing ----------
        To("separately|individually|side by side|next to each other", "compare"),
        To("(?<=(?:^| )compare (?:.* )?)against", "with"),
        To("cheaper(?! than \\d)", "less expensive"),
        To("(?<=which .*)costs? (?:the )?(?<m>more|less|most|least)", "is ${m} expensive"),
        To("costs? (?<m>more|less)(?= than (?!\\d))", "is ${m} expensive"),
        To("(?:the )?differences? (?:in|between)", "compare"),
        To("relative to|as opposed to|in comparison (?:to|with)|in contrast (?:to|with)", "compared to"),
        To($"(?<!(?:split|differ) )between(?= (?:the )?(?:{V}) and )", "compare"),
        To($"(?<=(?:^| )compare (?:.* )?)between(?= {Point} and )", "for"),
        To($"which(?: one)? is (?<m>more|less) expensive ,(?= (?:an? )?(?:{Types}) )", "which policy type is ${m} expensive ,"),
        To("^where(?= .*(?<!\\S)(?:most|fewest|least|highest|lowest)(?!\\S))", "in which region"),
        // "Which region has more claims?" asks for the most. With "than" it compares, and stays.
        To($"(?<=^(?:in |for )?(?:which|what) (?:\\d+ )?{Dimension} (?:(?!than(?!\\S)|more |less |fewer )\\S+ )*?)(?<w>more|higher|larger|bigger|greater|fewer|less|lower|smaller)(?! (?:expensive|costly|than|\\d))(?!.* than(?!\\S))",
            m => m.Groups["w"].Value switch { "more" => "most", "fewer" or "less" => "fewest", "lower" or "smaller" => "lowest", _ => "highest" }),

        // ---------- What a share is of, and "among" as a limit ----------
        To($"(?<s>{Rate}) (?<v>(?:is|are|was|were) {V}) (?:{Among}|of) (?<of>{The}(?:{V} )*{Records})", "${s} of ${of} ${v}"),
        To($"(?<s>{Rate}) (?:{Inside})(?= {The}(?:{V} )*{Records}(?!\\S))", "${s} of"),
        To($"(?:{Inside}|(?<=^(?:how many |.*{Rate} .*)?)out of)(?= {The}(?:(?:{V}|active|expired|new|older|younger) )*(?:{Records}|{V})(?!\\S))", "for"),
    ];

    /// <summary>Words that stay behind although Verity knows them, because they can be meant in more than one way. The reason says what to write instead.</summary>
    private static readonly (Regex Words, Why Why, string Reason)[] Unclear =
    [
        (Phrase("only|just|solely|exclusively"), Why.Unclear, "“Only” could mean that they have nothing else, which Verity can’t check together. Ask for customers with a motor policy and no home policy, for example."),
        (Phrase("best|worst|better|worse|good|bad|strongest|weakest|performs?|performing|performance"), Why.Unclear, "Best and worst depend on what you look at. Name the number, such as the most claims, the lowest average claim amount or the highest average premium."),
        (Phrase("unpaid|outstanding|open|closed|unresolved|resolved|accepted|successful|undecided"), Why.Unclear, "Verity can’t tell which claim status that means. A claim is paid, approved, pending or rejected, so use one of those, or “not paid”."),
        (Phrase("elderly|seniors?|old|young|youngest|oldest|middle-aged|adults?|children|kids|teenagers?"), Why.Unclear, "Verity can’t tell which ages that means. Write the age, such as “over 60” or “aged 18 to 29”."),
        (Phrase("recent|recently|lately|latest|last|past|ago|newest"), Why.Unclear, "Verity can’t tell exactly which time that means. Write it with a month or a year, such as “since March 2025”, “last year” or “in Q1 2025”."),
        (Phrase("rather|instead"), Why.Unclear, "“Rather than” could leave something out or compare the two. Write “paid claims”, or “compare paid and rejected claims”."),
        (Phrase("including|include|includes|included|plus"), Why.Unclear, "Everything is counted unless you set a limit, so Verity can’t tell what to include. Write only what you want, such as “rejected claims”, or “claims except rejected ones”."),
        (Phrase("rates?|approval"), Why.Unclear, "Verity knows the rejection rate. For any other, say what part of what you mean, such as “share of claims that are approved by region”."),
        (Phrase("annual|yearly|monthly|quarterly"), Why.Unclear, "Verity can’t tell whether you want one year or every year. Write “in 2025” or “by year”."),
        (Phrase("pay|pays|paying|spend|spends|cost|costs"), Why.Unclear, "Verity can’t tell which money that is. Name it: the premium is the agreed price of a policy for one year, and the claim amount is what was claimed."),
        (Phrase("spread|range|distribution"), Why.Unclear, "That could be how they divide over groups, or how far the numbers lie apart. Write “claims by region” or “standard deviation of claim amounts”, for example."),
        (Phrase("ratio|ratios|times|per|divided"), Why.Calculation, "Verity can’t work out that ratio. It can work out a share, such as “share of claims that are rejected”, and averages such as “claims per customer” or “claims per policy”."),
        (Phrase("difference|differences|correlation|correlated|relationship|variance|percentile|increase|increased|decrease|decreased|growth|grow|grew"), Why.Calculation, "Verity doesn’t work out that figure. It can show the numbers next to each other, such as “claims by year” or “compare average premium for men and women”."),
    ];

    /// <summary>The question with each known wording replaced. Words no rule knows stay as they are.</summary>
    public static string Plain(string question)
    {
        foreach (var (words, instead) in Rules) question = Spaces.Replace(words.Replace(question, instead), " ").Trim();
        return question;
    }

    /// <summary>Why a word that is left over can't be read, if it is one Verity knows.</summary>
    public static (Why Why, string Reason)? Reason(string word) => Unclear.Where(u => u.Words.IsMatch(word)).Select(u => ((Why, string)?)(u.Why, u.Reason)).FirstOrDefault();

    // ---------- Slips in writing ----------
    private static readonly string[] Vocabulary = "customers customer policies policy claims claim premium premiums region regions gender average median total number amount amounts status type types health motor rejected approved pending central north south women quarter month monthly percentage share highest lowest largest smallest which increase increased decrease decreased difference compare between change changed started joined".Split(' ');

    /// <summary>The one word from Ask's own vocabulary that this is a slip away from: a letter missing, added, wrong or in the wrong place. It is only ever offered, never assumed.</summary>
    public static string? Meant(string word)
    {
        if (word.Length < 4 || AskGate.Knows(word)) return null;
        var near = Vocabulary.Where(v => v[0] == word[0] && Slip(word, v)).ToList();
        return near.Count == 1 ? near[0] : null;
    }

    private static bool Slip(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 1) return false;
        var i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        return a.Length == b.Length ? i == a.Length || a[(i + 1)..] == b[(i + 1)..] || i + 1 < a.Length && a[i] == b[i + 1] && a[i + 1] == b[i] && a[(i + 2)..] == b[(i + 2)..]
            : a.Length > b.Length ? a[(i + 1)..] == b[i..] : a[i..] == b[(i + 1)..];
    }

    private static readonly Regex Spaces = new(" {2,}", RegexOptions.CultureInvariant);
    private static (Regex, MatchEvaluator) To(string words, string instead) => (Phrase(words), m => m.Result(instead));
    private static (Regex, MatchEvaluator) To(string words, MatchEvaluator instead) => (Phrase(words), instead);
}
