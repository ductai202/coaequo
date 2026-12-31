
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace Coaequo.Modules.Sources.Infrastructure;

public sealed record CsvDialect(string EncodingName, char Delimiter, bool HasHeader = true);
public sealed record CsvRecord(long RowNumber, IReadOnlyList<string> Cells, string? Problem = null);
public sealed class CsvImportException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

public static class CsvStream
{
    public const int ParserVersion = 1;
    public const int MaxFieldCharacters = 4_096;
    public const int MaxRecordCharacters = 32_768;
    public const int MaxFields = 128;
    private enum Mode { Start, Plain, Quoted, AfterQuote }

    public static void ValidateDialect(CsvDialect dialect)
    {
        if (dialect.EncodingName is not ("utf-8" or "windows-1258") ||
            dialect.Delimiter is not (',' or ';' or '\t') || !dialect.HasHeader)
            throw new CsvImportException("csv_dialect_confirmation_required");
    }

    public static async IAsyncEnumerable<CsvRecord> ReadAsync(Stream data, CsvDialect dialect,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ValidateDialect(dialect);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = dialect.EncodingName == "utf-8"
            ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true)
            : Encoding.GetEncoding(1258, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        using var reader = new StreamReader(data, encoding, detectEncodingFromByteOrderMarks: false,
            bufferSize: 8_192, leaveOpen: true);
        var buffer = new char[8_192];
        var cells = new List<string>();
        var cell = new StringBuilder();
        var mode = Mode.Start;
        var chars = 0;
        var skipLf = false;
        string? problem = null;
        long row = 0;

        while (true)
        {
            int length = await ReadBufferAsync(reader, buffer, ct);
            if (length == 0)
                break;
            for (var i = 0; i < length; i++)
            {
                var c = buffer[i];
                if (skipLf)
                {
                    skipLf = false;
                    if (c == '\n') continue;
                }
                if (mode != Mode.Quoted && c is '\r' or '\n')
                {
                    var entry = Finish();
                    skipLf = c == '\r';
                    yield return entry;
                    continue;
                }
                if (++chars > MaxRecordCharacters)
                    problem ??= "csv_row_too_large";
                if (c == '\0' || (char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
                    problem ??= "csv_invalid_character";
                if (mode == Mode.Quoted)
                {
                    if (c == '"') mode = Mode.AfterQuote;
                    else Append(c);
                    continue;
                }
                if (mode == Mode.AfterQuote && c == '"')
                {
                    Append('"');
                    mode = Mode.Quoted;
                    continue;
                }
                if (c == dialect.Delimiter)
                {
                    EndCell();
                    mode = Mode.Start;
                    continue;
                }
                if (mode == Mode.AfterQuote)
                    problem ??= "csv_unexpected_after_quote";
                if (mode == Mode.Start && c == '"')
                {
                    mode = Mode.Quoted;
                    continue;
                }
                if (c == '"')
                    problem ??= "csv_unexpected_quote";
                Append(c);
                mode = Mode.Plain;
            }
        }
        if (chars != 0 || cells.Count != 0 || cell.Length != 0 || mode != Mode.Start)
        {
            if (mode == Mode.Quoted)
                problem ??= "csv_unclosed_quote";
            yield return Finish();
        }
        if (row == 0)
            throw new CsvImportException("csv_header_required");

        void Append(char value)
        {
            if (cell.Length >= MaxFieldCharacters)
                problem ??= "csv_field_too_large";
            else if (chars <= MaxRecordCharacters)
                cell.Append(value);
        }

        void EndCell()
        {
            if (cells.Count == MaxFields)
                problem ??= "csv_too_many_fields";
            else
                cells.Add(cell.ToString().Normalize(NormalizationForm.FormC));
            cell.Clear();
        }

        CsvRecord Finish()
        {
            EndCell();
            var recordNumber = ++row;
            if (recordNumber == 1)
            {
                if (problem is not null)
                    throw new CsvImportException("csv_invalid_header");
                var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int j = 0; j < cells.Count; j++)
                {
                    var name = cells[j].Trim();
                    if (name.Length is < 1 or > 128 ||
                        name.Any(ch => char.GetUnicodeCategory(ch) is UnicodeCategory.Control or UnicodeCategory.Format) ||
                        !fields.Add(name))
                        throw new CsvImportException("csv_invalid_header");
                    cells[j] = name;
                }
                if (cells.Count < 2)
                    throw new CsvImportException("csv_dialect_confirmation_required");
            }
            else if (chars == 0)
                problem ??= "csv_blank_row";
            var result = new CsvRecord(recordNumber, problem is null ? cells.ToArray() : [], problem);
            cells.Clear();
            chars = 0;
            mode = Mode.Start;
            problem = null;
            return result;
        }
    }

    private static async ValueTask<int> ReadBufferAsync(StreamReader reader, char[] buffer, CancellationToken ct)
    {
        try
        {
            return await reader.ReadAsync(buffer.AsMemory(), ct);
        }
        catch (DecoderFallbackException)
        {
            throw new CsvImportException("csv_invalid_encoding");
        }
    }
}
