using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Coaequo.DataGenerator;
using Microsoft.VisualBasic.FileIO;
using Xunit;

namespace Coaequo.UnitTests.Simulator;

public sealed class GeneratorTests
{
    [Fact]
    public async Task Generates_reproducible_versioned_fixtures_and_exact_logical_row_accounting()
    {
        var left = Directory.CreateTempSubdirectory("coaequo-generator-left-");
        var right = Directory.CreateTempSubdirectory("coaequo-generator-right-");
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var a = await LearnerFixtureGenerator.GenerateAsync(42, 1000, left.FullName, ct);
            var b = await LearnerFixtureGenerator.GenerateAsync(42, 1000, right.FullName, ct);

            Assert.Equal(1000, a.LearnerRows);
            Assert.Equal(a.Version, b.Version);
            Assert.Equal(a.Files.ToArray(), b.Files.ToArray());
            foreach (var file in a.Files)
            {
                await using var stream = File.OpenRead(Path.Combine(left.FullName, file.Name));
                Assert.Equal(file.Bytes, stream.Length);
                Assert.Equal(file.Sha256, Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct)));
            }

            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var rows = ReadCsv(Path.Combine(left.FullName, "learners.csv"), new UTF8Encoding(false, true));
            Assert.Equal(["tms_id", "emp_no", "legal_name", "usr_mail", "st_cd", "hire_date", "source_version"], rows[0]);
            Assert.Equal(1001, rows.Count);
            Assert.Equal(rows[1], rows[2]);
            Assert.Equal(rows[1][1], rows[3][1]);
            Assert.NotEqual(rows[1][2], rows[3][2]);
            Assert.Equal(rows[5][3], rows[6][3]);
            Assert.NotEqual(rows[5][1], rows[6][1]);
            Assert.StartsWith("0", rows[1][1]);
            Assert.Contains(rows, row => row[5] == "03/04/2024");
            Assert.Contains(rows, row => row[2].Contains('\n', StringComparison.Ordinal));
            Assert.Equal(["1", "2", "3", "9"], rows.Skip(1).Select(row => row[4]).Distinct().Order().ToArray());

            var windows = ReadCsv(Path.Combine(left.FullName, "learner-encoding-windows-1258.csv"),
                Encoding.GetEncoding(1258, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback));
            Assert.Equal("Học viên mẫu", windows[1][2].Normalize(NormalizationForm.FormC));
            using var seed = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(left.FullName, "target-seed-cases.json"), ct));
            Assert.True(seed.RootElement.GetProperty("cases").GetArrayLength() >= 2);

            var manifestA = await File.ReadAllTextAsync(Path.Combine(left.FullName, "manifest.json"), ct);
            var manifestB = await File.ReadAllTextAsync(Path.Combine(right.FullName, "manifest.json"), ct);
            Assert.Equal(manifestA, manifestB);
            await Assert.ThrowsAsync<IOException>(() => LearnerFixtureGenerator.GenerateAsync(42, 1000, left.FullName, ct));
            Assert.Equal(manifestA, await File.ReadAllTextAsync(Path.Combine(left.FullName, "manifest.json"), ct));
        }
        finally
        {
            left.Delete(recursive: true);
            right.Delete(recursive: true);
        }
    }

    private static List<string[]> ReadCsv(string path, Encoding encoding)
    {
        using var parser = new TextFieldParser(path, encoding, detectEncoding: false);
        parser.SetDelimiters(",");
        parser.TrimWhiteSpace = false;
        var rows = new List<string[]>();
        while (!parser.EndOfData)
            rows.Add(parser.ReadFields()!);
        return rows;
    }
}
