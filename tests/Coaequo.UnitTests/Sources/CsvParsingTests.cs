
using System.Text;
using Coaequo.Modules.Sources.Contracts;
using Coaequo.Modules.Sources.Infrastructure;
using Xunit;

namespace Coaequo.UnitTests.Sources;

public sealed class CsvParsingTests
{
    [Fact]
    public async Task Quoted_multiline_and_escaped_quotes_have_one_logical_row()
    {
        var rows = await Read("employee,legal_name\r\n0012,\"Nguyễn\r\n\"\"An\"\"\"\r\n0013,Bình\r\n");
        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { "0012", "Nguyễn\r\n\"An\"" }, rows[1].Cells);
        Assert.Equal(3, rows[2].RowNumber);
    }

    [Fact]
    public async Task Windows_1258_uses_explicit_encoding_and_preserves_leading_zeros()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding cp = Encoding.GetEncoding(1258, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        await using var stream = new MemoryStream(cp.GetBytes("employee;legal_name\n0012;Vi\u00ea\u0323t"));
        var rows = new List<CsvRecord>();
        await foreach (var row in CsvStream.ReadAsync(stream, new("windows-1258", ';'), TestContext.Current.CancellationToken))
            rows.Add(row);
        Assert.Equal("0012", rows[1].Cells[0]);
        Assert.Equal("Việt", rows[1].Cells[1]);
    }

    [Fact]
    public async Task Wrong_delimiter_is_not_guessed()
    {
        var exception = await Assert.ThrowsAsync<CsvImportException>(() => Read("employee;legal_name\n0012;An"));
        Assert.Equal("csv_dialect_confirmation_required", exception.Code);
    }

    [Fact]
    public async Task Malformed_row_is_accounted_without_discarding_next_row()
    {
        var rows = await Read("employee,legal_name\n0012,\"An\"junk\n0013,Bình");
        Assert.Equal("csv_unexpected_after_quote", rows[1].Problem);
        Assert.Equal("0013", rows[2].Cells[0]);
    }

    [Fact]
    public async Task Unclosed_quote_is_rejected_at_end_of_file()
    {
        var rows = await Read("employee,legal_name\n0012,\"An\nBình");
        Assert.Equal("csv_unclosed_quote", rows[1].Problem);
    }

    [Fact]
    public async Task Oversized_field_is_rejected_and_following_record_is_preserved()
    {
        var rows = await Read($"employee,legal_name\n0012,{new string('x', CsvStream.MaxFieldCharacters + 1)}\n0013,Bình");
        Assert.Equal("csv_field_too_large", rows[1].Problem);
        Assert.Equal(2, rows[2].Cells.Count);
    }

    [Fact]
    public async Task Invalid_utf8_is_not_silently_replaced()
    {
        await using var stream = new MemoryStream(new byte[] { 0xC0, 0xAF });
        var exception = await Assert.ThrowsAsync<CsvImportException>(async () =>
        {
            await foreach (var _ in CsvStream.ReadAsync(stream, new("utf-8", ','), TestContext.Current.CancellationToken)) { }
        });
        Assert.Equal("csv_invalid_encoding", exception.Code);
    }

    [Theory]
    [InlineData("", SourceValueKind.Empty)]
    [InlineData(@"\N", SourceValueKind.Null)]
    [InlineData("N/A", SourceValueKind.Placeholder)]
    [InlineData("0012", SourceValueKind.Value)]
    public void Cell_presence_states_stay_distinct(string text, SourceValueKind expected) =>
        Assert.Equal(expected, SourceValue.FromCell(text).Kind);

    private static async Task<List<CsvRecord>> Read(string text)
    {
        await using var stream = new MemoryStream(new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray());
        var rows = new List<CsvRecord>();
        await foreach (var row in CsvStream.ReadAsync(stream, new("utf-8", ','), TestContext.Current.CancellationToken))
            rows.Add(row);
        return rows;
    }
}
