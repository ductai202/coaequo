using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Coaequo.DataGenerator;

public sealed record FixtureManifest(string Version, int Seed, int LearnerRows, IReadOnlyList<FixtureFile> Files);
public sealed record FixtureFile(string Name, string Encoding, int? LogicalRows, long Bytes, string Sha256);

public static class LearnerFixtureGenerator
{
    private const string Learners = "learners.csv";
    private const string WindowsEncoding = "learner-encoding-windows-1258.csv";
    private const string TargetCases = "target-seed-cases.json";
    private const string Manifest = "manifest.json";
    private const string Header = "tms_id,emp_no,legal_name,usr_mail,st_cd,hire_date,source_version";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    public const int MaximumRows = 1_000_000;

    public static async Task<FixtureManifest> GenerateAsync(int seed, int rows, string outputDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seed);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rows, MaximumRows);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        var directory = Directory.CreateDirectory(outputDirectory).FullName;
        foreach (var name in new[] { Learners, WindowsEncoding, TargetCases, Manifest, Manifest + ".tmp" })
        {
            var path = Path.Combine(directory, name);
            if (File.Exists(path) || Directory.Exists(path))
                throw new IOException($"Fixture output already exists: {name}. Choose a new output directory.");
        }

        await WriteLearnersAsync(Path.Combine(directory, Learners), seed, rows, cancellationToken);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var cp1258 = Encoding.GetEncoding(1258, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        // Vietnamese accents not in CP1258 use their encoded combining form, normalized by import.
        await using (var writer = CsvWriter(Path.Combine(directory, WindowsEncoding), cp1258))
        {
            await writer.WriteLineAsync(Header.AsMemory(), cancellationToken);
            await writer.WriteLineAsync(("TMS-ENC-1,00000888,Ho\u0323c viên mâ\u0303u," +
                "learner-encoding@example.invalid,1,2024-03-04,3").AsMemory(), cancellationToken);
        }

        await WriteJsonAsync(Path.Combine(directory, TargetCases), new
        {
            version = "s01-target-cases-v1",
            purpose = "Synthetic stale authority and target-owned fields. This manifest never seeds a real target.",
            cases = new[]
            {
                new
                {
                    employeeNumber = EmployeeNumber(4),
                    sourceVersion = 2,
                    existingTargetSourceVersion = 3,
                    existingTargetVersion = 7,
                    targetOwnedFields = new { displayName = "Target-owned sample A", language = "vi" },
                    expectedRule = "hold-newer-target-authority"
                },
                new
                {
                    employeeNumber = EmployeeNumber(5),
                    sourceVersion = 4,
                    existingTargetSourceVersion = 2,
                    existingTargetVersion = 5,
                    targetOwnedFields = new { displayName = "Target-owned sample B", language = "en" },
                    expectedRule = "update-source-owned-fields-only"
                }
            }
        }, cancellationToken);

        var manifest = new FixtureManifest("s01-learner-fixtures-v1", seed, rows,
        [
            await DescribeAsync(directory, Learners, "utf-8", rows, cancellationToken),
            await DescribeAsync(directory, WindowsEncoding, "windows-1258", 1, cancellationToken),
            await DescribeAsync(directory, TargetCases, "utf-8", null, cancellationToken)
        ]);
        // Publish the completion manifest only once its bytes are fully written.
        var staging = Path.Combine(directory, Manifest + ".tmp");
        await WriteJsonAsync(staging, manifest, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        File.Move(staging, Path.Combine(directory, Manifest), overwrite: false);
        return manifest;
    }

    private static async Task WriteLearnersAsync(string path, int seed, int rows, CancellationToken ct)
    {
        await using var writer = CsvWriter(path, Utf8);
        await writer.WriteLineAsync(Header.AsMemory(), ct);
        for (var index = 1; index <= rows; index++)
        {
            ct.ThrowIfCancellationRequested();
            var edge = index % 193;
            var actual = edge == 2 ? index - 1 : index;
            var employee = edge == 3 ? index - 2 : actual;
            var pseudorandom = StableMix(((ulong)(uint)seed << 32) | (uint)actual);
            var name = edge switch
            {
                3 => $"Divergent synthetic name {actual:D8}",
                8 => $"Học viên, \"Mẫu\"\nMã {actual:D8}",
                _ => $"Synthetic learner {actual:D8}-{pseudorandom % 97:D2}"
            };
            var mailboxOwner = edge == 6 ? index - 1 : actual;
            var status = (actual % 101) switch
            {
                4 => "2",
                5 => "3",
                7 => "9",
                > 90 => "2",
                > 82 => "3",
                _ => "1"
            };
            var hireDate = edge == 7 ? "03/04/2024" : new DateOnly(2020, 1, 1)
                .AddDays((int)(pseudorandom % 1700)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var sourceVersion = actual is 4 ? 2 : actual is 5 ? 4 : 1 + (int)(pseudorandom % 7);
            var line = string.Join(',', Quote(FormattableString.Invariant($"TMS-{actual:D8}")),
                EmployeeNumber(employee), Quote(name), FormattableString.Invariant($"learner-{mailboxOwner:D8}@example.invalid"),
                status, hireDate, sourceVersion.ToString(CultureInfo.InvariantCulture));
            await writer.WriteLineAsync(line.AsMemory(), ct);
        }
    }

    private static ulong StableMix(ulong x)
    {
        unchecked
        {
            x += 0x9e3779b97f4a7c15;
            x = (x ^ (x >> 30)) * 0xbf58476d1ce4e5b9;
            x = (x ^ (x >> 27)) * 0x94d049bb133111eb;
            return x ^ (x >> 31);
        }
    }

    private static string EmployeeNumber(int index) => index.ToString("D8", CultureInfo.InvariantCulture);

    private static string Quote(string value) => value.AsSpan().IndexOfAny(',', '"', '\n') < 0 && !value.Contains('\r', StringComparison.Ordinal)
        ? value
        : $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private static StreamWriter CsvWriter(string path, Encoding encoding) => new(
        NewFile(path), encoding, bufferSize: 64 * 1024) { NewLine = "\n" };

    private static FileStream NewFile(string path) => new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024,
        FileOptions.Asynchronous | FileOptions.SequentialScan);

    private static async Task WriteJsonAsync<T>(string path, T value, CancellationToken ct)
    {
        await using var stream = NewFile(path);
        await JsonSerializer.SerializeAsync(stream, value, Json, ct);
    }

    private static async Task<FixtureFile> DescribeAsync(string directory, string name, string encoding, int? rows, CancellationToken ct)
    {
        await using var stream = File.OpenRead(Path.Combine(directory, name));
        return new FixtureFile(name, encoding, rows, stream.Length, Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct)));
    }
}

public static class GeneratorCli
{
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        int? seed = null;
        int? rows = null;
        string? scenario = null;
        string? directory = null;
        if (args.Length == 1 && args[0] == "--help")
        {
            await output.WriteLineAsync("Usage: --seed <non-negative integer> --rows <1..1000000> --output <new fixture directory>");
            return 0;
        }

        try
        {
            for (var index = 0; index < args.Length; index += 2)
            {
                if (index + 1 >= args.Length)
                    throw new ArgumentException("Each argument needs a value.");

                var value = args[index + 1];
                switch (args[index])
                {
                    case "--seed" when seed is null && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedSeed):
                        seed = parsedSeed;
                        break;
                    case "--scenario" when scenario is null && value == MultiEntityFixtureGenerator.Scenario:
                        scenario = value;
                        break;
                    case "--rows" when rows is null && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedRows):
                        rows = parsedRows;
                        break;
                    case "--output" when directory is null && !string.IsNullOrWhiteSpace(value):
                        directory = value;
                        break;
                    default:
                        throw new ArgumentException("Invalid or duplicate argument.");
                }
            }

            if (scenario == MultiEntityFixtureGenerator.Scenario)
            {
                if (seed is null || directory is null || rows is not null)
                    throw new ArgumentException("Multi-entity fixtures require --seed and --output; do not pass --rows.");
                var multiEntity = await MultiEntityFixtureGenerator.GenerateAsync(seed.Value, directory, cancellationToken);
                await output.WriteLineAsync(FormattableString.Invariant(
                    $"Generated {multiEntity.LogicalRows} synthetic multi-entity CSV rows (source and evidence, {multiEntity.Version}). See manifest.json."));
                return 0;
            }

            if (seed is null || rows is null || directory is null)
                throw new ArgumentException("--seed, --rows and --output are required.");

            var manifest = await LearnerFixtureGenerator.GenerateAsync(seed.Value, rows.Value, directory, cancellationToken);
            await output.WriteLineAsync(FormattableString.Invariant($"Generated {manifest.LearnerRows} synthetic learner rows ({manifest.Version}). See manifest.json."));
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync(ex.Message);
            return 2;
        }
    }
}
