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

    [Theory, InlineData("development"), InlineData("holdout"), InlineData("second"), InlineData("third")]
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
