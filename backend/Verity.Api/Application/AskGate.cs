using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace Verity.Api.Application;

/// <summary>
/// Two checks on a question. <see cref="Sensitive"/> finds ids, contact details and exact days; Ask makes it first. <see cref="Problem"/>
/// adds a list of allowed words and decides whether a question may leave for an AI model. Ask sends nothing anywhere, so nothing
/// needs that answer today. It stays, with its tests, as the least that any later use of an outside model has to pass.
///
/// It can't recognise every person: a word on the list can also be a name, such as West or June, and a rare combination of
/// ordinary words can point to somebody. It lowers what can reach a model; it doesn't make a question anonymous.
/// </summary>
public static partial class AskGate
{
    /// <summary>To allow a word, add it here and a question that needs it to AskGateTests. Leave out words that are common first
    /// names or surnames (rose, mark, grace, bill, young): a question can do without them, and a name can't be told apart.</summary>
    private static readonly FrozenSet<string> Words = Set(
        """
        a an the this that these those it its they them their there here i me my we us our you your
        is are was were be been being am do does did done has have had having can could should would may might must
        isn't aren't wasn't weren't don't doesn't didn't hasn't haven't can't what's which's that's there's how's
        and or but not no nor if then than as so also only just still yet already else either neither both
        of in on at by for from to into with without within between among across over under above below up down off out
        about around per via versus vs during before after since until till through against along together
        what which who whose when where why how much many more most less least few fewer fewest some any all every each other others another
        same different similar various several enough very too again ever never always often usually rarely sometimes

        show list give tell find get count sum add calculate compute compare rank sort sorted order ordered group grouped split break broken
        filter include including exclude excluding see view display want need know like please help explain describe summarise summarize summary
        make made come came go went happen happened look looks change changed changes grow grew grown growing increase increased increasing
        decrease decreased decreasing drop dropped fall fell fallen rise rising risen differ differs vary varies

        number numbers total totals average averages mean median sums maximum minimum highest lowest high low higher lower largest smallest biggest
        large small larger smaller big bigger top bottom greatest greater equal equals exactly roughly approximately ratio rate rates share shares percent
        percentage percentages proportion fraction half third quarter quarters double twice once distribution breakdown spread range deviation standard variance
        percentile trend trends pattern difference differences correlation value values figure figures result results overall combined altogether
        zero one two three four five six seven eight nine ten hundred thousand million first second fourth fifth last next previous latest earliest recent recently
        current currently now past future new newest older oldest younger youngest old

        year years yearly month months monthly week weeks weekly weekday weekdays days daily time times date dates period periods annual annually
        january february march april june july august september october november december
        jan feb mar apr jun jul aug sep sept oct nov dec ago q1 q2 q3 q4 olds whats

        customer customers policy policies policyholder policyholders claim claims claimed claiming claimant claimants person people member members
        id ids age ages aged gender genders sex region regions area areas type types kind kinds category categories status statuses state states
        premium premiums amount amounts price prices cost costs money sold sell worth join joined joining start starts started starting end ends ended ending
        expire expires expired expiring active inactive open closed length duration lasts run running begin begins began valid
        paid pay pays paying payment payments payout payouts unpaid approved approve approval rejected reject rejection declined denied pending waiting accepted settled
        health motor home life car cars vehicle vehicles house insurance insured cover covered coverage female male women men woman man
        north south east west central file files submit submitted hold holds holding own owns received receive
        customer_id policy_id claim_id age_group join_date start_date end_date claim_date

        groups avg min likely likelihood chance popular common frequent frequently busiest quietest expensive cheapest cheap profitable profit loss losses
        income revenue earned decision decisions awaiting outstanding compared comparison relative happens happening apply applied belong belongs
        expected typical typically normal unusual gap contribution contribute contributes account accounts
        comes coming gone goes going gets got getting use uses used using take takes taken took become became fast faster fastest slow slower slowest
        good better bad worse worst whole entire mostly mainly separate separately exceed exceeds exceeding spend spent spending charge charged line pie
        agent agents broker brokers branch branches product products channel channels renewal renewals renewed cancelled canceled cancellation
        cancellations signed sign bring brings bringing brought sees seeing saw seen say says said think thinks known believe
        size sizes cheaper costly spring summer autumn winter season seasons seasonal morning evening night decade decades
        ask asked asking answers questions added adding affect affects affected afford ahead allow allowed almost although
        amongst apart appear appears arrive arrived aside attract attracts away back base based basis because behind besides beyond
        bit bought buy buys buying call called cause causes caused certain certainly check checked choose chosen clear clearly close closing
        collect collected collecting combine complete completed concerning condition consider considered contain contains continue continued correct
        create created cut deal deals depend depends detail details determine develop drive drives driven due effect effects empty enter entered even
        evenly everyone everything everywhere example examples except expect expects extra face fact factor factors fail failed far fair fairly feel
        final finally finish finished fit fits flat focus follow followed following follows form former forward free full fully further general generally
        generate generated generates giving gives given great handle handled hard hardly heavy helpful hit huge idea ideas impact
        important improve improved improving indicate initial instead interested interesting involve involved involves issue issued issues item items job
        keep keeps keeping kept key lack late later lead leading leads leave leaves leaving left let level levels light limit limited limits link linked
        listed little load loaded lose losing lost lot lots main maintain majority manage managed mention met middle minority miss moment move moved moving
        myself name names near nearly necessary nobody none nothing notice obvious offer offered offers okay one's ones online opposed option
        options ordinary otherwise ourselves outside owner owners pair part particular particularly parts pass passed peak peaks people's perform
        performance performing personal place placed places plan plans play point points poor position positive possible possibly potential prefer
        present pretty previously probably problem problems process processed produce produced produces provide provided public purchase purchased put
        quality quick quickly quiet quite raise raised rather reach reached reaching read ready real really reason reasons reduce reduced refer regarding
        regardless regular regularly relate relation relationship relevant remain remained remaining remains remove repeat repeated replace reported
        reports represent request require required respective respectively rest return returned returns reverse right rough safe scale
        section seem seems segment segments selected self send sent serious set sets settle shift shown shows side significant significantly similarly
        simple simply single skew slight slightly slowly smallish someone something somewhat soon source special specific specifically stand
        standing stay stayed step steps stop stopped straight strong subject such suggest suggests supposed sure surprising switch switched
        tend tends term terms test themselves therefore thing things though throughout tie tied tool track tracked treat true try turn turned turnover
        unique unless unlike update updated upward upwards downward downwards useful user users volume volumes wait waited waits
        wanted wants way ways well whatever whenever whether wide widely win won work worked working works world write written wrong
        best live lives living long longer longest round rounded insure insures
        yes yours yourself will renew lapse lapsed lapses lapsing receiving register registered filed filing
        discount discounts fraud fraudulent risk risks refund refunds refunded commission forecast predict event events incident incidents

        data row rows record records table chart graph column columns statistics overview report question answer available missing unknown
        """);

    /// <summary>These may be written with a capital letter anywhere. Any other capital inside a sentence may begin a name.</summary>
    private static readonly FrozenSet<string> Capitals = Set(
        """
        i january february march april may june july august september october november december jan feb mar apr jun jul aug sep sept oct nov dec
        north south east west central health motor home life female male paid approved pending rejected q1 q2 q3 q4
        """);

    /// <summary>Months that are also first names. They pass only where a month belongs: "in June", "June 2025".</summary>
    private static readonly FrozenSet<string> NamedMonths = Set("april may june august jan");
    private static readonly FrozenSet<string> BeforeMonth = Set("in since until till before after during between last next each every");
    /// <summary>A number after one of these is taken for an id.</summary>
    private static readonly FrozenSet<string> Things = Set("customer customers policy policies policyholder policyholders claim claims claimant person member id ids number customer_id policy_id claim_id");
    /// <summary>A long number is an amount only after one of these.</summary>
    private static readonly FrozenSet<string> Comparing = Set("over under above below than least most exactly equal equals to between and of worth");

    private const string Not = "This question wasn’t sent to an AI model. ";
    private const string Date = "It seems to name an exact day. Use a month or a year instead, such as March 2025.";
    private const string Identifier = "It holds something that looks like an id, a contact detail, a long number or an unusual symbol. Ask about a group instead, such as a region, an age group or a policy type.";
    private const string MonthOrName = Not + "A month on its own can also be a name. Add the year, such as June 2025.";

    /// <summary>Null: no id, contact detail, long number or exact day was found. Otherwise what to tell the person, without repeating anything they wrote.</summary>
    public static string? Sensitive(string question)
    {
        var text = Plain(question);
        if (WrittenDate.IsMatch(text) || SpokenDate.IsMatch(Filler.Replace(text, " "))) return Date;
        if (Token.Matches(text).Sum(t => t.Length) != text.Length) return Identifier; // something no token covers, such as @, # or C00042
        var parts = Parts(text);
        if (parts.Count(t => char.IsAsciiDigit(t.Value[0])) > 4) return Identifier; // a long number in pieces, whatever is between them
        var about = ""; // the last word that can say what a number is
        for (var i = 0; i < parts.Count; i++)
        {
            var (token, before, after) = (parts[i].Value, i > 0 ? parts[i - 1].Value : ".", i + 1 < parts.Count ? parts[i + 1].Value : "");
            if (char.IsAsciiLetter(token[0]) && token.ToLowerInvariant() is not ("is" or "was" or "the")) about = token;
            if (!char.IsAsciiDigit(token[0])) continue;
            var next = after == "," && i + 2 < parts.Count ? parts[i + 2].Value : after;
            if (next != "" && char.IsAsciiDigit(next[0]) && Year.IsMatch(token) != Year.IsMatch(next)) return Date; // in pieces: 2025-03, 14
            if (after != "" && char.IsAsciiDigit(after[0])) return Identifier; // a phone number in pieces
            var year = Year.IsMatch(token);
            if (Things.Contains(about) && !(year && about.EndsWith('s'))) return Identifier; // customer 42, customer_id = 42
            if (!year && !token.Contains(',') && token.Split('.', '-').Any(n => n.Length > 3) && !Comparing.Contains(before)) return Identifier;
        }
        return null;
    }

    /// <summary>Null: the question may be sent to a model. Otherwise what to tell the person, without repeating anything they wrote.</summary>
    public static string? Problem(string question)
    {
        if (Sensitive(question) is { } found) return Not + found;
        var text = Plain(question);
        var parts = Parts(text);
        for (var i = 0; i < parts.Count; i++)
        {
            var (token, before, after) = (parts[i].Value, i > 0 ? parts[i - 1].Value : ".", i + 1 < parts.Count ? parts[i + 1].Value : "");
            if (!char.IsAsciiLetter(token[0])) continue;
            var word = token.EndsWith("'s", StringComparison.OrdinalIgnoreCase) && !Words.Contains(token) ? token[..^2] : token;
            var capital = token.Any(char.IsAsciiLetterUpper);
            if (!Words.Contains(word) || capital && !Capitals.Contains(word) && (word.Equals("will", StringComparison.OrdinalIgnoreCase) || before is not ("." or "?" or "!"))) return Unknown(text, parts[i].Index);
            if (NamedMonths.Contains(word) && (capital || word != "may") && !BeforeMonth.Contains(before) && !Year.IsMatch(after)) return MonthOrName;
        }
        return null;
    }

    /// <summary>An ordinary word from the list, so a message may repeat it. Any other word could be a name.</summary>
    public static bool Knows(string word) => Words.Contains(word);

    private static string Plain(string question) => question.Replace('’', '\'').Replace('‘', '\'').Replace('–', '-').Replace('—', '-');
    private static List<Match> Parts(string text) => Token.Matches(text).Where(t => !string.IsNullOrWhiteSpace(t.Value)).ToList();

    private static string Unknown(string text, int at) =>
        $"{Not}Word {text[..at].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length + 1} isn’t one Verity can check, so it could be a name. Use simple words for customers, policies and claims, and ask about a group instead of a person.";

    private static FrozenSet<string> Set(string words) => words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    // Words, marks and spaces; and numbers: 2025-03, 30-39, 1,000,000 or up to six digits with two decimals. Never a leading zero, as ids have.
    [GeneratedRegex(@"\s+|[.,?!:;()%/+'""<>=&-]|(?<!\w)(?:[A-Za-z]+(?:['_][A-Za-z]+)*|[Qq][1-4])(?!\w)|(?<![\w.,/-])(?:(?:19|20)[0-9]{2}-(?:0[1-9]|1[0-2])|[1-9][0-9]{0,3}-[1-9][0-9]{0,3}|[1-9][0-9]{0,2}(?:,[0-9]{3}){1,2}|0|[1-9][0-9]{0,5}(?:\.[0-9]{1,2})?|0\.[0-9]{1,2})(?![\w/]|[-.,][0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex Token { get; }

    // 2025-03-14, 14.3.2025, 3/14 and 14th.
    [GeneratedRegex(@"[0-9]{1,4}\s*[-/.]\s*[0-9]{1,2}\s*[-/.]\s*[0-9]{1,4}|\b[0-9]{1,2}(?:st|nd|rd|th)\b|\b[0-9]{1,2}/[0-9]{1,2}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WrittenDate { get; }

    // 14 March, March 14, first of March and day 14, once the words and marks between them are gone.
    private const string Month = "(?:jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|june?|july?|aug(?:ust)?|sept?(?:ember)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?)";
    private const string Day = "(?:(?!(?:19|20)[0-9]{2}\\b)[0-9]{1,4}|first|second|third|fourth|fifth|one|two|three|four|five|six|seven|eight|nine|ten)";
    [GeneratedRegex($@"\b(?:{Month} {Day}|{Day} (?:of )?{Month}|day {Day})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpokenDate { get; }
    [GeneratedRegex(@"[^A-Za-z0-9]+(?:the[^A-Za-z0-9]+)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Filler { get; }

    [GeneratedRegex("^(?:19|20)[0-9]{2}(?:-(?:0[1-9]|1[0-2]|(?:19|20)[0-9]{2}))?$")]
    private static partial Regex Year { get; }
}
