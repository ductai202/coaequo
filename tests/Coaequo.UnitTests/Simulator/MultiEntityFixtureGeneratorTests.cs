using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Coaequo.DataGenerator;
using Microsoft.VisualBasic.FileIO;

namespace Coaequo.UnitTests.Simulator;

public sealed class MultiEntityFixtureGeneratorTests
{
    [Fact]
    public async Task Cli_emits_exact_repeatable_typed_fixture_files_and_independent_case_references()
    {
        using var scratch = new ScratchDirectory();
        var ct = TestContext.Current.CancellationToken;
        var first = scratch.Child("first");
        var second = scratch.Child("second");
        var otherSeed = scratch.Child("other-seed");
        Assert.Equal(0, (await RunAsync(first, "42", ct)).Code);
        Assert.Equal(0, (await RunAsync(second, "42", ct)).Code);
        Assert.Equal(0, (await RunAsync(otherSeed, "43", ct)).Code);

        var manifestBytes = await File.ReadAllBytesAsync(Path.Combine(first, "manifest.json"), ct);
        Assert.Equal(manifestBytes, await File.ReadAllBytesAsync(Path.Combine(second, "manifest.json"), ct));
        using var manifest = JsonDocument.Parse(manifestBytes);
        var root = manifest.RootElement;
        Assert.Equal("s02-multi-entity-fixtures-v2", root.GetProperty("version").GetString());
        Assert.Equal(42, root.GetProperty("seed").GetInt32());
        Assert.Equal(27, root.GetProperty("logicalRows").GetInt32());

        var expectedRows = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["legacy-tms-learner.csv"] = 6, ["legacy-lms-learner.csv"] = 3, ["target-export-learner.csv"] = 2,
            ["legacy-tms-course.csv"] = 3, ["legacy-lms-course.csv"] = 2, ["target-export-course.csv"] = 2,
            ["legacy-tms-enrollment.csv"] = 5, ["legacy-lms-enrollment.csv"] = 2, ["target-export-enrollment.csv"] = 2
        };
        var metadata = root.GetProperty("files").EnumerateArray()
            .ToDictionary(file => file.GetProperty("name").GetString()!, StringComparer.Ordinal);
        Assert.Equal(expectedRows.Keys.Order().ToArray(), metadata.Keys.Order().ToArray());
        Assert.Equal(10, Directory.EnumerateFileSystemEntries(first).Count());

        var rowsByFile = new Dictionary<string, List<string[]>>(StringComparer.Ordinal);
        foreach (var (name, expectedCount) in expectedRows)
        {
            var file = metadata[name];
            var csv = Path.Combine(first, name);
            var bytes = await File.ReadAllBytesAsync(csv, ct);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(second, name), ct));
            Assert.Equal(file.GetProperty("bytes").GetInt64(), bytes.LongLength);
            Assert.Equal(file.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
            Assert.Equal("utf-8", file.GetProperty("encoding").GetString());

            var entity = name[(name.LastIndexOf('-') + 1)..^4];
            var (system, idColumn, purpose) = name switch
            {
                _ when name.StartsWith("legacy-tms-", StringComparison.Ordinal) => ("LegacyTms", "tms_id", "sourceInput"),
                _ when name.StartsWith("legacy-lms-", StringComparison.Ordinal) => ("LegacyLms", "lms_id", "sourceEvidence"),
                _ => ("TargetExport", "target_id", "evidenceOnly")
            };
            Assert.Equal(system, file.GetProperty("sourceSystem").GetString());
            Assert.Equal(entity, file.GetProperty("entityKind").GetString());
            Assert.Equal(purpose, file.GetProperty("purpose").GetString());
            Assert.Equal(expectedCount, file.GetProperty("logicalRows").GetInt32());

            var rows = ReadCsv(csv);
            rowsByFile.Add(name, rows);
            Assert.Equal(expectedCount + 1, rows.Count);
            var tail = entity switch
            {
                "learner" => "emp_no,legal_name,usr_mail,st_cd,hire_date,source_version",
                "course" => "course_code,course_revision,title,source_version",
                _ => "emp_no,course_code,course_revision,session_start_date,enrollment_status,source_version"
            };
            if (name == "legacy-lms-enrollment.csv")
                tail += ",progress_contract,intro_state,intro_version,assessment_state,assessment_version";
            Assert.Equal((idColumn + "," + tail).Split(','), rows[0]);
            Assert.All(rows.Skip(1), row => Assert.Equal(rows[0].Length, row.Length));
            Assert.Equal("SHARED-001", rows[1][0]);
        }
        Assert.NotEqual(metadata["legacy-tms-learner.csv"].GetProperty("sha256").GetString(),
            Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(otherSeed, "legacy-tms-learner.csv"), ct))));

        var learners = rowsByFile["legacy-tms-learner.csv"];
        Assert.Equal(learners[1], learners[2]); // exact same row, not only same natural key
        Assert.Equal("000001", learners[1][1]);
        Assert.Equal(learners[1][1], learners[3][1]);
        Assert.NotEqual(learners[1][2], learners[3][2]);
        Assert.Equal(learners[1][3], learners[4][3]); // same mailbox, different employees
        Assert.NotEqual(learners[1][1], learners[4][1]);
        Assert.Equal("9", learners[5][4]);

        var courses = rowsByFile["legacy-tms-course.csv"];
        Assert.Equal("000042", courses[1][1]);
        Assert.Equal(courses[1][1], courses[2][1]);
        Assert.Equal("01", courses[1][2]);
        Assert.Equal("02", courses[2][2]);

        var enrollments = rowsByFile["legacy-tms-enrollment.csv"];
        Assert.Equal("2024-04-03", enrollments[1][4]);
        Assert.Equal("03/04/2024", enrollments[2][4]);
        Assert.Equal("000099", enrollments[3][1]); // no learner in any source
        Assert.Equal("000003", enrollments[4][1]); // learner has unknown status
        Assert.DoesNotContain(rowsByFile.Where(pair => pair.Key.EndsWith("-learner.csv", StringComparison.Ordinal))
            .SelectMany(pair => pair.Value.Skip(1)), row => row[1] == "000099");
        Assert.Equal(enrollments[1][1..], rowsByFile["target-export-enrollment.csv"][1][1..]); // good branch
        var lmsEnrollment = rowsByFile["legacy-lms-enrollment.csv"];
        Assert.Equal(enrollments[1][1..], lmsEnrollment[1][1..7]);
        Assert.Equal(new[] { "synthetic-mandatory-v1", "Completed", "4", "Completed", "3" }, lmsEnrollment[1][7..]);
        Assert.Equal("InProgress", lmsEnrollment[2][5]);
        Assert.Equal(new[] { "synthetic-mandatory-v1", "Completed", "4", "InProgress", "4" }, lmsEnrollment[2][7..]);
        Assert.NotEqual(enrollments[5][3], rowsByFile["target-export-enrollment.csv"][2][3]); // equal row count is not ref proof

        var expectedCases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["exact-duplicate"] = "Duplicate", ["divergent-learner"] = "Conflict", ["shared-mailbox"] = "NoAutoLink",
            ["source-and-entity-overlap"] = "Distinct", ["course-revisions"] = "Distinct",
            ["ambiguous-session-date"] = "Hold", ["missing-parent"] = "Hold", ["unknown-parent"] = "Hold",
            ["independent-good-branch"] = "Comparable", ["disputed-enrollment-status"] = "Conflict",
            ["wrong-target-parent"] = "Mismatch", ["affirmative-mandatory-progress"] = "Comparable",
            ["incomplete-mandatory-progress"] = "Hold"
        };
        var cases = root.GetProperty("expectations").EnumerateArray()
            .ToDictionary(item => item.GetProperty("id").GetString()!, StringComparer.Ordinal);
        Assert.Equal(expectedCases.Keys.Order().ToArray(), cases.Keys.Order().ToArray());
        foreach (var (id, outcome) in expectedCases)
        {
            var item = cases[id];
            Assert.Equal(outcome, item.GetProperty("expected").GetString());
            var refs = item.GetProperty("rows").EnumerateArray().ToArray();
            Assert.NotEmpty(refs);
            foreach (var reference in refs)
            {
                var file = reference.GetProperty("file").GetString()!;
                var row = reference.GetProperty("row").GetInt32();
                Assert.InRange(row, 2, rowsByFile[file].Count); // row 1 is the header
            }
        }
        Assert.Equal(0, (await RunAsync(scratch.Child("fresh"), "42", ct)).Code);
    }

    [Fact]
    public async Task Cli_rejects_existing_destination_and_row_count_override_and_leaves_no_completion_on_cancellation()
    {
        using var scratch = new ScratchDirectory();
        var ct = TestContext.Current.CancellationToken;
        var existing = Directory.CreateDirectory(scratch.Child("existing")).FullName;
        var sentinel = Path.Combine(existing, "keep.txt");
        await File.WriteAllTextAsync(sentinel, "untouched", ct);

        Assert.Equal(2, (await RunAsync(existing, "42", ct)).Code);
        Assert.Equal("untouched", await File.ReadAllTextAsync(sentinel, ct));
        Assert.Single(Directory.EnumerateFileSystemEntries(existing));

        var rejected = scratch.Child("rejected");
        Assert.Equal(2, (await RunAsync(rejected, "42", ct, "--rows", "100000")).Code);
        Assert.False(Directory.Exists(rejected));
        var cancelled = scratch.Child("cancelled");
        using var cancelledSource = new CancellationTokenSource();
        cancelledSource.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(cancelled, "42", cancelledSource.Token));
        Assert.False(Directory.Exists(cancelled));
    }

    [Fact]
    public async Task Legacy_cli_still_matches_direct_v1_manifest_and_artifact_bytes()
    {
        using var scratch = new ScratchDirectory();
        var ct = TestContext.Current.CancellationToken;
        var cli = scratch.Child("legacy-cli");
        var direct = scratch.Child("legacy-direct");
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.Equal(0, await GeneratorCli.RunAsync(["--seed", "42", "--rows", "8", "--output", cli], output, error, ct));
        var expected = await LearnerFixtureGenerator.GenerateAsync(42, 8, direct, ct);
        Assert.Equal("s01-learner-fixtures-v1", expected.Version);
        Assert.Equal("Generated 8 synthetic learner rows (s01-learner-fixtures-v1). See manifest.json." + Environment.NewLine, output.ToString());
        Assert.Empty(error.ToString());
        foreach (var name in expected.Files.Select(file => file.Name).Append("manifest.json"))
            Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(direct, name), ct),
                await File.ReadAllBytesAsync(Path.Combine(cli, name), ct));
    }

    private static async Task<(int Code, string Error)> RunAsync(string path, string seed, CancellationToken ct, params string[] extra)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await GeneratorCli.RunAsync(["--scenario", "multi-entity", "--seed", seed, "--output", path, .. extra], output, error, ct);
        return (code, error.ToString());
    }

    private static List<string[]> ReadCsv(string path)
    {
        using var parser = new TextFieldParser(path, new UTF8Encoding(false, true), detectEncoding: false);
        parser.SetDelimiters(",");
        parser.TrimWhiteSpace = false;
        var rows = new List<string[]>();
        while (!parser.EndOfData)
            rows.Add(parser.ReadFields()!);
        return rows;
    }

    private sealed class ScratchDirectory : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("coaequo-s02-fixture-tests-");
        public string Child(string name) => Path.Combine(directory.FullName, name);
        public void Dispose() => directory.Delete(recursive: true);
    }
}
