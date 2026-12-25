using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Verity.Api.Application;
using Verity.Api.Domain;

namespace Verity.Api.Tests;

/// <summary>Recognising a file's layout. The examples are shared with the worker's test_read_job.py, so the two can't drift apart.</summary>
public class FileCheckTests
{
    public static TheoryData<string> Names { get; } = [.. Cases().Select(c => c.GetProperty("name").GetString()!)];

    private static JsonElement[] Cases([CallerFilePath] string here = "") =>
        JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "../../worker/tests/formats.json")))!;

    private static (CsvCheck.Problem? Problem, string Layout) Read(string text, string dataset = "customers") =>
        (FileCheck.Run(new MemoryStream(Encoding.UTF8.GetBytes(text)), Datasets.Find(dataset)!, out var layout), JsonSerializer.Serialize(layout));

    [Theory, MemberData(nameof(Names))]
    public void Reads_or_refuses_the_shared_examples(string name)
    {
        var c = Cases().Single(x => x.GetProperty("name").GetString() == name);
        var (problem, layout) = Read(c.GetProperty("text").GetString()!);
        if (c.TryGetProperty("formats", out var formats))
        {
            Assert.Null(problem);
            Assert.True(JsonElement.DeepEquals(formats, JsonSerializer.Deserialize<JsonElement>(layout).GetProperty("formats")), layout);
            return;
        }
        Assert.Equal((c.GetProperty("code").GetString(), "null"), (problem?.Code, layout));
        if (c.TryGetProperty("line", out var line)) Assert.StartsWith($"Line {line}", problem!.Reason);
        Assert.DoesNotContain("C1", problem!.Reason);
        Assert.DoesNotContain("London", problem.Reason);
    }

    /// <summary>Tokens, lines and the first bytes that straddle the reader's buffer must come out whole.</summary>
    [Fact]
    public void Reads_a_long_json_file_across_buffer_edges()
    {
        var text = new StringBuilder("[");
        for (var i = 0; i < 40_000; i++) text.Append(i == 0 ? "" : ",\n").Append($$"""{"id": "C{{i}}", "city": "Zürich", "age": {{i % 90}}}""");
        var (problem, layout) = Read(text + "]");
        Assert.Null(problem);
        Assert.Equal("""{"formats":[{"kind":"json","records":40000,"columns":3}]}""", layout);
        Assert.StartsWith("Line 40001 ", Read(text + ",\n]").Problem!.Reason);
    }

    [Fact]
    public void Hostile_files_are_refused_at_once()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("unsupported_structure", Read(new string('[', 1_000_000)).Problem!.Code);
        Assert.Equal("unsupported_structure", Read(string.Concat(Enumerable.Repeat("{\"a\":", 100_000))).Problem!.Code);
        Assert.Equal("invalid_json", Read("[{\"a\": \"" + new string('x', 5_000_000)).Problem!.Code);
        Assert.Equal("invalid_header", Read("{" + string.Join(',', Enumerable.Range(0, 5000).Select(i => $"\"f{i}\": 1")) + "}").Problem!.Code);
        Assert.Equal("invalid_header", Read(string.Concat(Enumerable.Range(0, 5000).Select(i => $"f{i}: 1\n"))).Problem!.Code);
        Assert.NotNull(Read("a: " + new string('x', 5_000_000)).Problem);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"{clock.Elapsed}");
    }
}
