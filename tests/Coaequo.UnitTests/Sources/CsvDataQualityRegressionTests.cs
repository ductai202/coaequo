using System.Text;
using Coaequo.Modules.Sources.Contracts;
using Coaequo.Modules.Sources.Infrastructure;
using Xunit;

namespace Coaequo.UnitTests.Sources;

public sealed class CsvDataQualityRegressionTests
{
    [Fact]
    public async Task Utf8_bom_and_decomposed_vietnamese_preserve_text_identifiers()
    {
        var rows = await ReadAsync(" employee , legal_name \r\n00017,Vie\u0323\u0302t\r\n", bom: true);

        Assert.Equal(2, rows.Count);
        Assert.Equal(new[] { "employee", "legal_name" }, rows[0].Cells);
        Assert.Null(rows[1].Problem);
        Assert.Equal("Vi\u1ec7t", rows[1].Cells[1]);
        var identity = SourceValue.FromCell(rows[1].Cells[0]);
        Assert.Equal(new SourceValue(SourceValueKind.Value, "00017"), identity);
        Assert.Equal("Integer", ProfileClassifier.Classify(rows[1].Cells[0]));
    }

    [Fact]
    public async Task Declared_tab_dialect_keeps_embedded_tab_and_multiline_note_in_one_record()
    {
        var rows = await ReadAsync("employee\tnote\r\n00017\t\"A,B;C\tD\r\nsecond line\"\r\n00018\tend", delimiter: '\t');

        Assert.Equal(3, rows.Count);
        Assert.All(rows, row => Assert.Null(row.Problem));
        Assert.Equal(new[] { "00017", "A,B;C\tD\r\nsecond line" }, rows[1].Cells);
        Assert.Equal(3, rows[2].RowNumber);
        Assert.Equal(new[] { "00018", "end" }, rows[2].Cells);
    }

    [Fact]
    public async Task Blank_row_explicit_empty_cell_and_short_row_have_distinct_shapes()
    {
        var rows = await ReadAsync("employee,department\r\n00017,\r\n\r\n00018\r\n00019, \t");

        Assert.Equal(5, rows.Count);
        Assert.Null(rows[1].Problem);
        Assert.Equal(new[] { "00017", "" }, rows[1].Cells);
        Assert.Equal(new SourceValue(SourceValueKind.Empty, ""), SourceValue.FromCell(rows[1].Cells[1]));
        Assert.Equal("csv_blank_row", rows[2].Problem);
        Assert.Empty(rows[2].Cells);
        Assert.Equal(4, rows[3].RowNumber);
        Assert.Null(rows[3].Problem);
        Assert.Equal("00018", Assert.Single(rows[3].Cells));
        Assert.Null(rows[4].Problem);
        Assert.Equal(new SourceValue(SourceValueKind.Value, " \t"), SourceValue.FromCell(rows[4].Cells[1]));
        Assert.Equal("Whitespace", ProfileClassifier.Classify(rows[4].Cells[1]));
    }

    [Fact]
    public async Task Canonically_equivalent_headers_are_rejected_after_normalization()
    {
        var exception = await Assert.ThrowsAsync<CsvImportException>(() =>
            ReadAsync(" Vi\u1ec7t ,Vie\u0323\u0302t\r\nA,B\r\n", bom: true));

        Assert.Equal("csv_invalid_header", exception.Code);
    }

    [Theory]
    [InlineData("2024-02-29", "IsoDate")]
    [InlineData("29/02/2024", "SlashDate")]
    [InlineData("2026-02-29", "Text")]
    public void Profile_requires_a_real_calendar_day(string value, string expected) =>
        Assert.Equal(expected, ProfileClassifier.Classify(value));

    private static async Task<List<CsvRecord>> ReadAsync(string text, char delimiter = ',', bool bom = false)
    {
        var encoding = new UTF8Encoding(bom, throwOnInvalidBytes: true);
        await using var stream = new MemoryStream(encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray());
        var rows = new List<CsvRecord>();
        await foreach (var row in CsvStream.ReadAsync(stream, new("utf-8", delimiter), TestContext.Current.CancellationToken))
            rows.Add(row);
        return rows;
    }
}
