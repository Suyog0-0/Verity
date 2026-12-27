namespace Verity.Api.Application;

/// <summary>
/// Turns a query into SQL. Table and column names come from <see cref="Schema"/>, everything else is fixed text here, and every value
/// is a parameter. So nothing a person writes can become part of the SQL.
/// </summary>
public static class AskSql
{
    public static (string Sql, IReadOnlyList<object> Values) Build(AskQuery query)
    {
        Schema.Validate(query);
        var values = new List<object>();
        var of = query.Measure.Of;
        // Filters on what is counted "per" something belong inside the count, so that those without any still count as zero.
        var inner = query.Measure is Per ? query.Where.Where(f => Schema.Owner(f) > of).ToList() : [];
        var outer = query.Where.Except(inner).ToList();

        var select = query.By.Select(g => $"{Group(g)} as {Schema.Name(g).Replace(' ', '_')}").ToList();
        var from = $"ask.{Schema.Plural(of)} {Alias(of)}";
        string number, name;
        (string Sql, string Name)[] others = []; // the counts behind a percentage or an average
        switch (query.Measure)
        {
            case Calculation c:
                var column = Column(c.Field);
                number = c.Aggregate switch
                {
                    Aggregate.Average => $"round(avg({column}), 2)",
                    Aggregate.Total => $"sum({column})",
                    Aggregate.Median => $"round((percentile_cont(0.5) within group (order by {column}))::numeric, 2)",
                    Aggregate.Largest => $"max({column})",
                    Aggregate.Smallest => $"min({column})",
                    _ => $"round(stddev({column}), 2)",
                };
                name = $"{(c.Aggregate == Aggregate.StandardDeviation ? "standard_deviation_of" : c.Aggregate.ToString().ToLowerInvariant())}_{Schema.Of(c.Field).Label.Replace(' ', '_')}";
                break;
            case Share s:
                var part = $"count(*) filter (where {string.Join(" and ", s.Conditions.Select(f => Where(f, of, values)))})";
                (number, name) = ($"round(100.0 * {part} / nullif(count(*), 0), 2)", s.Conditions is [Is { Not: false, Values: [var only] }] ? $"{only.ToLowerInvariant()}_percent" : "share_percent");
                others = [(part, $"matching_{Schema.Plural(of)}"), ("count(*)", $"all_{Schema.Plural(of)}")];
                break;
            case Split:
                (number, name, others) = ("round(100.0 * count(*) / nullif(sum(count(*)) over (), 0), 2)", "share_percent", [("count(*)", $"number_of_{Schema.Plural(of)}")]);
                break;
            case Per p:
                var id = Schema.Singular(of) + "_id";
                var owner = p.What - of == 1 ? Alias(p.What) : Alias(p.What - 1); // the row that names the customer or policy
                var needed = Upwards(p.What, inner.Select(Schema.Owner).Append(owner == Alias(p.What) ? p.What : p.What - 1).Min());
                from += $" left join (select {owner}.{id}, count(*) as k from ask.{Schema.Plural(p.What)} {Alias(p.What)}{needed}{Clause(inner, p.What, values)} group by {owner}.{id}) x on x.{id} = {Alias(of)}.{id}";
                (number, name) = ("round(coalesce(sum(x.k), 0) / nullif(count(*), 0), 2)", $"{Schema.Plural(p.What)}_per_{Schema.Singular(of)}");
                others = [("coalesce(sum(x.k), 0)", $"number_of_{Schema.Plural(p.What)}"), ("count(*)", $"number_of_{Schema.Plural(of)}")];
                break;
            default:
                // Grouped by something below it, a row can appear several times, so each is counted once in a group.
                var down = query.By.Any(g => Schema.Of(g.Field).Entity > of);
                (number, name) = (down ? $"count(distinct {Alias(of)}.{Schema.Singular(of)}_id)" : "count(*)", $"number_of_{Schema.Plural(of)}");
                break;
        }
        var conditions = query.Measure is Share share ? share.Conditions : [];
        var used = query.By.Select(g => Schema.Of(g.Field).Entity).Concat(outer.Concat(conditions).Where(f => f is not Has).Select(Schema.Owner)).Append(of).ToList();
        from += Downwards(of, used.Max()) + Upwards(of, used.Min());
        select.Add($"{number} as {name}");
        select.AddRange(others.Select(o => $"{o.Sql} as {o.Name}"));
        var sql = $"select {string.Join(", ", select)} from {from}{Clause(outer, of, values)}";
        if (query.By.Count == 0) return (sql, values);

        var numbers = others.Select(o => o.Name).Prepend(name).ToList();
        var groups = query.By.Select(g => Schema.Name(g).Replace(' ', '_')).ToList();
        sql += $" group by {string.Join(", ", query.By.Select((_, i) => i + 1))}";
        if (query.Measure is Count or Split && query.By is [{ Grain: null, Field: var field }])
        {
            // A region without any claims has no row of its own, so "the fewest" would name the wrong one. List every possible group.
            var possible = query.Where.OfType<Is>().Where(f => f.Field == field).Aggregate(Schema.Of(field).Values.AsEnumerable(), (left, f) => left.Where(v => f.Values.Contains(v) != f.Not));
            var rows = string.Join(" union all ", possible.Select(v => { values.Add(v); return $"select ${values.Count}::text as {groups[0]}"; }));
            sql = $"select v.{groups[0]}, {string.Join(", ", numbers.Select(n => $"coalesce(k.{n}, 0) as {n}"))} from ({rows}) v left join ({sql}) k on k.{groups[0]} = v.{groups[0]}";
        }
        var direction = query.Order == Order.High ? "desc" : "asc";
        if (query.Top is not { } top)
            return ($"select * from ({sql}) y order by {(query.Order == Order.None ? "" : $"{name} {direction} nulls last, ")}{string.Join(", ", groups)}", values);
        // By rank, so that groups with the same number are all shown instead of one of them at random.
        values.Add((long)top);
        var shown = string.Join(", ", groups.Concat(numbers));
        return ($"select {shown} from (select {shown}, rank() over (order by {name} {direction} nulls last) as place from ({sql}) y) z where place <= ${values.Count} order by place, {groups[0]}", values);
    }

    /// <summary>
    /// Who is behind each number of <see cref="Build"/>, for <see cref="AskContext"/>: for the same rows in the same groups, how many different customers and records,
    /// how many customers inside and outside a share, the largest part that one customer has, and whether every value is the same. No customer is named in the result.
    /// </summary>
    public static (string Sql, IReadOnlyList<object> Values) BuildSupport(AskQuery query)
    {
        Schema.Validate(query);
        var values = new List<object>();
        var of = query.Measure.Of;
        var counted = query.Measure is Per per ? per.What : of; // an average number of claims rests on the customers who have some
        IReadOnlyList<Filter> parts = query.Measure is Share share ? share.Conditions : [];
        var used = query.By.Select(g => Schema.Of(g.Field).Entity).Concat(query.Where.Concat(parts).Where(f => f is not Has).Select(Schema.Owner)).Concat([of, counted]).ToList();
        var from = $"ask.{Schema.Plural(counted)} {Alias(counted)}{Downwards(counted, used.Max())}{Upwards(counted, (Entity)Math.Min((int)used.Min(), (int)Entity.Policies))}";
        var groups = query.By.Select((_, i) => $"g{i + 1}").ToList();
        string Listed(IEnumerable<string> columns) => string.Concat(columns.Select(c => c + ", "));
        var id = $"{Alias(counted)}.{Schema.Singular(counted)}_id";
        var part = parts.Count == 0 ? "0" : $"count(distinct {id}) filter (where {string.Join(" and ", parts.Select(f => Where(f, of, values)))})";
        var column = query.Measure is Calculation c ? Column(c.Field) : "0";
        var person = counted == Entity.Customers ? "u.customer_id" : "p.customer_id";
        var each = $"select {Listed(query.By.Select((g, i) => $"{Group(g)} as {groups[i]}"))}{person} as person, count(distinct {id}) as n, {part} as inside, sum({column}) as amount, min({column}) as least_value, max({column}) as most_value"
            + $" from {from}{Clause(query.Where, of, values)} group by {Listed(query.By.Select((_, i) => $"{i + 1}"))}{person}";
        return ($"select {Listed(groups)}count(*) as people, sum(n) as records, count(*) filter (where inside > 0) as people_inside, count(*) filter (where n > inside) as people_outside,"
            + " greatest(max(n) / sum(n), coalesce(max(amount) / nullif(sum(amount), 0), 0)) as largest_part, case when min(least_value) = max(most_value) then 1 else 0 end as all_the_same"
            + $" from ({each}) e{(groups.Count == 0 ? "" : $" group by {string.Join(", ", groups)}")}", values);
    }

    private static string Alias(Entity entity) => entity switch { Entity.Customers => "u", Entity.Policies => "p", _ => "c" };
    private static string Column(Field field) => $"{Alias(Schema.Of(field).Entity)}.{Schema.Of(field).Column}";

    private static string Group(Group group) => group.Grain switch
    {
        null => Column(group.Field),
        Grain.Year => $"to_char({Column(group.Field)}, 'YYYY')", // text, so that a year is never taken for the number that was asked for
        Grain.Quarter => $"to_char({Column(group.Field)}, 'YYYY-\"Q\"Q')",
        _ => $"to_char({Column(group.Field)}, 'YYYY-MM')",
    };

    private const string ToPolicy = " join ask.policies p on p.policy_id = c.policy_id", ToCustomer = " join ask.customers u on u.customer_id = p.customer_id";
    /// <summary>One row each: this never repeats anything.</summary>
    private static string Upwards(Entity from, Entity to) => (from == Entity.Claims && to < Entity.Claims ? ToPolicy : "") + (to == Entity.Customers && from > Entity.Customers ? ToCustomer : "");
    /// <summary>Several rows each: only for counting distinct ids.</summary>
    private static string Downwards(Entity from, Entity to) =>
        (from == Entity.Customers && to > from ? " join ask.policies p on p.customer_id = u.customer_id" : "") + (to == Entity.Claims && from < to ? " join ask.claims c on c.policy_id = p.policy_id" : "");

    private static string Clause(IReadOnlyList<Filter> filters, Entity of, List<object> values) => filters.Count == 0 ? "" : " where " + string.Join(" and ", filters.Select(f => Where(f, of, values)));

    private static string Where(Filter filter, Entity of, List<object> values)
    {
        string P(object value) { values.Add(value); return $"${values.Count}"; }
        switch (filter)
        {
            case Is f: return $"{Column(f.Field)} {(f.Not ? "not in" : "in")} ({string.Join(", ", f.Values.Select(P))})";
            case Number { Compare: Compare.Between } f: return $"{Column(f.Field)} between {P(f.Value)} and {P(f.To!.Value)}";
            case Number f: return $"{Column(f.Field)} {f.Compare switch { Compare.Over => ">", Compare.AtLeast => ">=", Compare.Under => "<", Compare.AtMost => "<=", _ => "=" }} {P(f.Value)}";
            case During { From: null } f: return $"{Column(f.Field)} < {P(f.Before!.Value)}";
            case During { Before: null } f: return $"{Column(f.Field)} >= {P(f.From!.Value)}";
            case During f: return $"{Column(f.Field)} >= {P(f.From!.Value)} and {Column(f.Field)} < {P(f.Before!.Value)}";
            case Cover { Expired: true } f: return $"p.end_date < {P(f.From)}";
            case Cover f: return $"p.start_date < {P(f.Before)} and p.end_date >= {P(f.From)}";
            case Has f:
                // The ids with enough of them. A sub-query of its own, so the rows being counted or added are never repeated.
                var id = Schema.Singular(of) + "_id";
                var parent = f.Entity - of == 1 ? f.Entity : f.Entity - 1;
                var ids = $"select {Alias(parent)}.{id} from ask.{Schema.Plural(f.Entity)} {Alias(f.Entity)}{Upwards(f.Entity, f.Where.Select(w => Schema.Owner(w)).Append(parent).Min())}{Clause(f.Where, f.Entity, values)} group by {Alias(parent)}.{id}";
                var many = f switch
                {
                    { Min: 0, Max: 0 } or { Min: 1, Max: null } => "",
                    { Min: 0 } => $" having count(*) > {P((long)f.Max!)}",
                    { Max: null } => $" having count(*) >= {P((long)f.Min)}",
                    _ => $" having count(*) between {P((long)f.Min)} and {P((long)f.Max!)}",
                };
                return $"{Alias(of)}.{id} {(f.Min == 0 ? "not in" : "in")} ({ids}{many})";
            default: throw new InvalidQuery("Verity doesn’t have that filter.");
        }
    }
}
