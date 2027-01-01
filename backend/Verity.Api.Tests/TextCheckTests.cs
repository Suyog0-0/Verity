using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Verity.Api.Application;
using Verity.Api.Domain;

namespace Verity.Api.Tests;

/// <summary>
/// Finding the table in the messy files of worker/tests/text. What is found is kept in layouts.json, and the worker's test_text.py reads the files with exactly
/// that, against the right answers. VERITY_WRITE_LAYOUTS=development writes what is found for one set.
/// </summary>
public class TextCheckTests
{
    private static string Folder([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "../../worker/tests/text");

    private static JsonElement Load(string name) => JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(Folder(), name)));

    private static object? Found(string text, string dataset, Encoding? encoding = null)
    {
        encoding ??= new UTF8Encoding(false);
        var problem = FileCheck.Run(new MemoryStream([.. encoding.GetPreamble(), .. encoding.GetBytes(text)]), Datasets.Find(dataset)!, out var layout);
        return problem is null ? layout : new { problem.Code };
    }

    private static string Json(string text, string dataset = "customers", Encoding? encoding = null) => JsonSerializer.Serialize(Found(text, dataset, encoding));

    /// <summary>These were refused before. Which column is which is asked later, and a name that comes twice never matches a column by itself.</summary>
    [Theory]
    [InlineData("C00001,34,female,North,2020-01-01\nC00002,35,female,North,2020-01-01\n", 2, 5, 5, false)]
    [InlineData("customer_id,age,gender,region,join_date,\nC1,34,F,North,2020-01-01,x\n", 1, 6, 6, true)]
    [InlineData("customer_id,age,,gender,region,join_date\nC1,34,x,F,North,2020-01-01\n", 1, 6, 6, true)]
    [InlineData("customer_id,age,,gender,region,join_date\nC1,34,,F,North,2020-01-01\nC2,34,,F,North,2020-01-01\n", 2, 5, 6, true)] // an empty column without a name
    [InlineData("customer_id,age,age,gender,region,join_date\nC1,34,34,F,North,2020-01-01\n", 1, 6, 6, true)]
    public void Reads_a_table_without_names_or_with_odd_ones(string text, int records, int columns, int width, bool names) =>
        Assert.Contains($$"""{"kind":"delimited","separator":",","records":{{records}},"columns":{{columns}},"width":{{width}},"line":1,"names":{{(names ? "true" : "false")}},"uneven":0}""", Json(text));

    [Theory, InlineData(false), InlineData(true)]
    public void Reads_utf_16_with_its_mark(bool bigEndian) =>
        Assert.Equal("""{"formats":[{"kind":"delimited","separator":"\t","records":1,"columns":5}]}""",
            Json("customer_id\tage\tgender\tregion\tjoin_date\nC1\t34\tF\tNorth\t2020-01-01\n", encoding: new UnicodeEncoding(bigEndian, true)));

    /// <summary>The first line may be a record although it looks like names, and a line of names or a total may stand between records. Then the careful reader gets the file, and a person is asked where nobody can tell.</summary>
    [Theory]
    [InlineData("Asha;Butwal;female\nHari;Butwal;male\nMaya;Dharan;female\n", 2)] // only words, and one of the first line comes again
    [InlineData("first;city;sex\nHari;Butwal;male\nMaya;Dharan;female\n", 0)]
    [InlineData("first;city;sex\nHari;Butwal;male\nfirst;city;sex\nMaya;Dharan;female\n", 1)]
    [InlineData("first;city;sex\nHari;Butwal;male\nMaya;Dharan;female\nTotal: 2;;\n", 1)]
    [InlineData("Our clients\nC00001;34;Butwal;male\nC00002;35;Dharan;female\nC00003;36;Dharan;male\nC00004;37;Butwal;male\nC00005;38;Butwal;male\nC00006;39;Dharan;male\n", 1)] // a title, and no names
    [InlineData("Client;Age;City\nC00001;34;Butwal;male\nC00002;35;Dharan;female\nC00003;36;Dharan;male\nC00004;37;Butwal;male\nC00005;38;Butwal;male\n", -1)] // a name is missing, and nobody knows which
    public void Asks_or_reads_with_care_when_the_first_line_is_in_doubt(string text, int careful)
    {
        var found = Json(text);
        Assert.Equal(careful < 0, found.Contains("Code"));
        Assert.Equal(Math.Max(careful, 0), found.Split("\"uneven\"").Length - 1);
    }

    /// <summary>The borders of the reader, as docs/v3/text-files.md names them. Each of these is refused, and none is read by guessing.</summary>
    [Theory]
    [InlineData("glued names")]
    [InlineData("blanks and no names")]
    [InlineData("windows-1252")]
    [InlineData("a letter")]
    public void Refuses_what_it_cannot_read(string what)
    {
        string Rows(Func<int, string> row) => string.Concat(Enumerable.Range(1, 30).Select(i => row(i) + "\n"));
        var text = what switch
        {
            "glued names" => "customeridagecity\n" + Rows(i => $"C{i:00000}{20 + i}Butwal"),
            "blanks and no names" => Rows(i => $"C{i:00000} {7 * i} {(i % 3 == 0 ? "Butwal" : i % 3 == 1 ? "New Road Pokhara" : "Dharan Ward")} {(i % 2 == 0 ? "male" : "female")}"),
            "windows-1252" => "customer_id,age,gender,region,join_date\n" + Rows(i => $"C{i:00000},34,F,Zürich,2020-01-01"),
            _ => "Dear team,\n\nplease find the claims of last month below.\nThe one from Butwal is still open, as you know.\n\nRegards\n",
        };
        Assert.Contains("Code", Json(text, encoding: what == "windows-1252" ? Encoding.Latin1 : null));
    }

    /// <summary>These look like tables, but reading them as one would show two records as one, a label as a column or a word as a name. All were offered before 1 January 2027.</summary>
    [Theory]
    [InlineData("{0};{1};{2};{3}", "id=C{0:00000};age={1};sex={2};town={3}", true)]
    [InlineData("id;age;sex;id;age;sex", "C{0:00000};{1};{2};D{0:00000};{1};{2}", true)]
    [InlineData("id -> age -> sex -> town", "C{0:00000} -> {1} -> {2} -> {3}", true)]
    [InlineData("id:age:sex:town", "C{0:00000}:{1}:{2}:{3}", false)]
    [InlineData("\u2502 id     \u2502 age \u2502 sex    \u2502 town   \u2502", "\u2502 C{0:00000} \u2502 {1}  \u2502 {2,-6} \u2502 {3,-6} \u2502", false)]
    [InlineData("id     age sex      town", "C{0:00000}  {1} {2,-6} {3,6}", false)]
    public void Reads_a_table_and_nothing_that_only_looks_like_one(string names, string row, bool refused)
    {
        string Row(int i) => string.Format(row, i, 20 + i, i % 2 == 0 ? "male" : "female", i % 3 == 0 ? "Butwal" : "Dharan");
        var found = Json((names.Contains('{') ? "" : names + "\n") + string.Concat(Enumerable.Range(1, 30).Select(i => Row(i) + "\n")));
        Assert.Equal(refused, found.Contains("Code"));
        if (!refused) Assert.Contains("\"columns\":4", found);
    }

    /// <summary>Two stray marks with rows between them: they were read as one value before, and the rows were gone.</summary>
    [Fact]
    public void Whole_rows_never_end_up_in_one_value()
    {
        const string row = "C1,34,F,North,2020-01-01\n", names = "customer_id,age,gender,region,join_date\n";
        Assert.Contains("\"uneven\":", Json(names + row + "C2,34,F,North,\"2020-01-01\n" + row + row + "\"\n" + row)); // so the careful reader gets it, and sets that row aside
    }

    [Theory, InlineData("development"), InlineData("holdout"), InlineData("second"), InlineData("third"), InlineData("mixed"), InlineData("fresh"), InlineData("whole"), InlineData("odd"), InlineData("odd-fresh"), InlineData("odd-last")]
    public void Finds_the_same_table_as_before(string set)
    {
        var found = Load($"{set}.json").EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!, c => Found(c.GetProperty("text").GetString()!, c.GetProperty("dataset").GetString()!));
        var path = Path.Combine(Folder(), "layouts.json");
        var saved = File.Exists(path) ? Load("layouts.json").EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value) : [];
        if (Environment.GetEnvironmentVariable("VERITY_WRITE_LAYOUTS") == set)
        {
            saved[set] = found;
            File.WriteAllText(path, JsonSerializer.Serialize(saved, new JsonSerializerOptions { WriteIndented = false }).Replace("},\"", "},\n\"") + "\n");
            return;
        }
        Assert.True(JsonElement.DeepEquals((JsonElement)saved[set]!, JsonSerializer.SerializeToElement(found)));
    }
}
