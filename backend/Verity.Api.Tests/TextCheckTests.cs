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

    /// <summary>Two stray marks with rows between them: they were read as one value before, and the rows were gone.</summary>
    [Fact]
    public void Whole_rows_never_end_up_in_one_value()
    {
        const string row = "C1,34,F,North,2020-01-01\n", names = "customer_id,age,gender,region,join_date\n";
        Assert.Contains("\"uneven\":", Json(names + row + "C2,34,F,North,\"2020-01-01\n" + row + row + "\"\n" + row)); // so the careful reader gets it, and sets that row aside
    }

    [Theory, InlineData("development"), InlineData("holdout"), InlineData("second"), InlineData("third"), InlineData("whole")]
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
