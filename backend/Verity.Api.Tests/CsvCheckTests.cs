using System.Text;
using Verity.Api.Application;
using Verity.Api.Domain;

namespace Verity.Api.Tests;

public class CsvCheckTests
{
    private const string Customers = "customer_id,age,gender,region,join_date\n";

    private static string? Check(string dataset, byte[] bytes) => FileCheck.Run(new MemoryStream(bytes), Datasets.Find(dataset)!, out _)?.Code;

    [Theory]
    [InlineData("customers", Customers + "C1,34,F,North,2020-01-01\n")]
    [InlineData("policies", "policy_id,customer_id,type,premium,start_date,end_date\nP1,C1,auto,100,2020-01-01,2021-01-01\n")]
    [InlineData("claims", "claim_id,policy_id,claim_date,amount,status\r\nL1,P1,2020-02-02,50.00,paid\r\n")]
    [InlineData("customers", "\uFEFF" + Customers + "C1,34,F,\"North, Upper\",2020-01-01")] // BOM, quoted comma, no final newline
    [InlineData("customers", Customers + "C1,-5,,NORTH,not a date\n")] // messy values are Phase 4's job
    public void Accepts_well_formed_files(string dataset, string csv) => Assert.Null(Check(dataset, Encoding.UTF8.GetBytes(csv)));

    [Theory]
    [InlineData("missing_column", "customer_id,age,gender,region\nC1,34,F,North\n")]
    [InlineData("no_header", "C00001,34,female,North,2020-01-01\nC00002,35,female,North,2020-01-01\n")]
    [InlineData("unnamed_column", "customer_id,age,gender,region,join_date,\nC1,34,F,North,2020-01-01,x\n")]
    [InlineData("unnamed_column", "customer_id,age,,gender,region,join_date\nC1,34,x,F,North,2020-01-01\n")]
    [InlineData("invalid_csv", Customers + "C1,34,F,North,2020-01-01,x\n")]
    [InlineData("duplicate_column", "customer_id,age,gender,region,join_date,note,note\nC1,34,F,North,2020-01-01,a,b\n")]
    [InlineData("invalid_header", "customer_id,age,gender,region,join_date,\"no\nte\"\nC1,34,F,North,2020-01-01,a\n")]
    [InlineData("duplicate_column", "customer_id,age,age,gender,region,join_date\nC1,34,34,F,North,2020-01-01\n")]
    [InlineData("wrong_dataset", "claim_id,policy_id,claim_date,amount,status\nL1,P1,2020-02-02,50.00,paid\n")]
    [InlineData("invalid_csv", Customers + "C1,34,F\n")]
    [InlineData("invalid_csv", Customers + "C1,34,\"F\"x,North,2020-01-01\n")]
    [InlineData("invalid_csv", Customers + "C1,34,\0,North,2020-01-01\n")]
    [InlineData("empty_file", "")]
    [InlineData("empty_file", Customers)]
    public void Rejects_malformed_files(string code, string csv) => Assert.Equal(code, Check("customers", Encoding.UTF8.GetBytes(csv)));

    /// <summary>Which column is which is asked later. Here it only matters that the file could hold everything Verity needs.</summary>
    [Theory]
    [InlineData("id,years,sex,area,joined\nC1,34,F,North,2020-01-01\n\nC2,35,F,North,2020-01-01\n", 2, 5)]
    [InlineData("customer_id,age,gender,region,join_date,notes\nC1,34,F,North,2020-01-01,hi\n", 1, 6)]
    [InlineData("customer_id,age,gender,region,join_date,,\nC1,34,F,North,2020-01-01,,\nC2,35,F,North,2020-01-01\n", 2, 5)] // separators after the last column, as spreadsheets write them
    [InlineData("customer_id,age,gender,region,join_date\nC1,34,F,North,2020-01-01,,\n", 1, 5)]
    [InlineData("customer_id,age,gender,join_date\nC1,34,F,2020-01-01\n", 1, 4)] // every row can be given one region
    public void Accepts_other_columns_and_says_how_the_file_was_read(string csv, int records, int columns)
    {
        Assert.Null(FileCheck.Run(new MemoryStream(Encoding.UTF8.GetBytes(csv)), Datasets.Find("customers")!, out var layout));
        Assert.Equal($$"""{"formats":[{"kind":"delimited","separator":",","records":{{records}},"columns":{{columns}}}]}""", System.Text.Json.JsonSerializer.Serialize(layout));
    }

    [Fact]
    public void A_file_with_exactly_veritys_columns_needs_no_layout()
    {
        FileCheck.Run(new MemoryStream(Encoding.UTF8.GetBytes(Customers + "C1,34,F,North,2020-01-01\n")), Datasets.Find("customers")!, out var layout);
        Assert.Null(layout);
    }

    [Fact]
    public void Rejects_text_that_is_not_utf8() =>
        Assert.Equal("invalid_encoding", Check("customers", [.. Encoding.UTF8.GetBytes(Customers), 0xFF, 0xFE, 0x41]));

    /// <summary>All rows at once, so that a person doesn't upload the file again for each of them.</summary>
    [Fact]
    public void Names_the_rows_with_another_number_of_values_and_never_what_is_in_them()
    {
        string Said(params string[] rows) => FileCheck.Run(new MemoryStream(Encoding.UTF8.GetBytes(Customers + string.Join("\n", rows))), Datasets.Find("customers")!, out _)!.Reason;
        const string fine = "C1,34,F,North,2020-01-01", few = "C2,SECRET,F", many = "C3,34,F,SECRET, Upper,2020-01-01";
        Assert.Equal("Data row 2 has 3 values, but the header has 5 columns. A value that holds a comma itself needs quotation marks around it.", Said(fine, few, fine));
        Assert.Equal("6 data rows don't have 5 values, as the header has: row 1 has 3, row 2 has 6, row 4 has 3, row 5 has 3, row 6 has 6, and 1 more. A value that holds a comma itself needs quotation marks around it.", Said(few, many, fine, few, few, many, few));
    }

    [Theory]
    [InlineData(new byte[] { 0x50, 0x4B, 3, 4, 20, 0 }, "workbook")]
    [InlineData(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1 }, "workbook")]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x63, 0 }, "UTF-16")]
    [InlineData(new byte[] { 0xFE, 0xFF, 0, 0x63 }, "UTF-16")]
    [InlineData(new byte[] { 0x50 }, "empty|header|laid out|missing")] // shorter than any mark
    public void Says_what_a_file_is_when_it_is_not_text_that_can_be_read(byte[] file, string word) =>
        Assert.Matches(word, FileCheck.Run(new MemoryStream(file), Datasets.Find("customers")!, out _)!.Reason);

    [Fact]
    public void Messages_never_quote_the_file()
    {
        var headerless = "C1,34,F,SECRET-REGION,2020-01-01\n"u8.ToArray();
        var problem = FileCheck.Run(new MemoryStream(headerless), Datasets.Find("customers")!, out _);
        Assert.DoesNotContain("SECRET", problem!.Reason);
    }

    [Theory]
    [InlineData(60_000, "a\n")] // took seconds, and four times as long for every doubling
    [InlineData(1, "a")]
    public void An_endless_row_is_refused_at_once(int lines, string text)
    {
        var csv = Encoding.UTF8.GetBytes("customer_id,age,gender,region,join_date\n\"" + (lines > 1 ? string.Concat(Enumerable.Repeat(text, lines)) : new string('a', 200_000)));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("invalid_csv", FileCheck.Run(new MemoryStream(csv), Datasets.Find("customers")!, out _)?.Code);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"{clock.Elapsed}");
    }

    /// <summary>Only a quotation mark that starts a value opens one, so an inch sign doesn't join the rows below it.</summary>
    [Fact]
    public void A_quotation_mark_inside_a_value_is_still_fine() =>
        Assert.Null(Check("customers", Encoding.UTF8.GetBytes(Customers + "C0,34,F,5\" North,2020-01-01\n" + string.Concat(Enumerable.Repeat("C1,34,F,North,2020-01-01\n", 5000)))));

    [Theory]
    [InlineData("a,b\nc,d", "a|b;c|d")]
    [InlineData("a,\r\n\n  \n,b\r", "a|;|b")] // blank lines are skipped, empty values aren't
    [InlineData("\"a,\"\"b\"\"\", c \n", "a,\"b\"| c ")]
    [InlineData(" \"a\" ,b\"c\"\n", "a|b\"c\"")]
    [InlineData("\"a\r\n\nb\",c", "a\r\n\nb|c")]
    public void Reads_values_exactly(string csv, string expected)
    {
        var reader = new CsvReader(new StringReader(csv));
        var rows = new List<string>();
        while (reader.ReadRow() is { } row) rows.Add(string.Join('|', row));
        Assert.Equal(expected, string.Join(';', rows));
    }

    /// <summary>Values and quoted pairs that straddle the reader's buffer must come out whole.</summary>
    [Fact]
    public void Reads_values_across_buffer_edges()
    {
        for (var length = 16370; length < 16390; length++)
        {
            var reader = new CsvReader(new StringReader($"{new string('x', length)},\"a\"\"\r\nb\"\r\nlast"));
            Assert.Equal([new string('x', length), "a\"\r\nb"], reader.ReadRow()!);
            Assert.Equal(["last"], reader.ReadRow()!);
            Assert.Null(reader.ReadRow());
        }
    }

    [Fact]
    public void A_line_break_inside_quotes_is_still_fine() =>
        Assert.Null(FileCheck.Run(new MemoryStream("customer_id,age,gender,region,join_date\nC1,34,F,\"No\nrth\",2020-01-01\n"u8.ToArray()), Datasets.Find("customers")!, out _));
}
