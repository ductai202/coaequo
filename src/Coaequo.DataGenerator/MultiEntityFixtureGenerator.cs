using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Coaequo.DataGenerator;

public sealed record MultiSourceFixtureFile(string Name, string SourceSystem, string EntityKind, string Purpose, string Encoding,
    int LogicalRows, long Bytes, string Sha256);

public sealed record FixtureRowReference(string File, int Row);

public sealed record MultiEntityFixtureExpectation(string Id, string Expected, string Reason,
    IReadOnlyList<FixtureRowReference> Rows);

public sealed record MultiSourceScenarioManifest(string Version, int Seed, string CalendarFormat, int LogicalRows,
    IReadOnlyList<MultiSourceFixtureFile> Files, IReadOnlyList<MultiEntityFixtureExpectation> Expectations);

/// <summary>A tiny synthetic case portfolio. Expected observations are fixture oracles, not migration or target results.</summary>
public static class MultiEntityFixtureGenerator
{
    public const string Scenario = "multi-entity";
    private const string ManifestName = "manifest.json";
    private const string Version = "s02-multi-entity-fixtures-v2";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    private const string TmsLearner = "legacy-tms-learner.csv";
    private const string LmsLearner = "legacy-lms-learner.csv";
    private const string TargetLearner = "target-export-learner.csv";
    private const string TmsCourse = "legacy-tms-course.csv";
    private const string LmsCourse = "legacy-lms-course.csv";
    private const string TargetCourse = "target-export-course.csv";
    private const string TmsEnrollment = "legacy-tms-enrollment.csv";
    private const string LmsEnrollment = "legacy-lms-enrollment.csv";
    private const string TargetEnrollment = "target-export-enrollment.csv";

    public static async Task<MultiSourceScenarioManifest> GenerateAsync(int seed, string outputDirectory, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seed);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ct.ThrowIfCancellationRequested();
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        if (File.Exists(directory) || Directory.Exists(directory))
            throw new IOException("Multi-entity fixture output already exists. Choose a new output directory.");
        var parent = Path.GetDirectoryName(directory)
            ?? throw new ArgumentException("A new child output directory is required.", nameof(outputDirectory));
        Directory.CreateDirectory(parent);

        var fixtures = Fixtures(seed);
        // Write only into a new sibling directory, then publish by a no-overwrite rename on the same volume.
        // An interrupted generation cannot publish a partial completed manifest at the requested path.
        var stage = Path.Combine(parent, ".coaequo-s02-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var files = new List<MultiSourceFixtureFile>(fixtures.Length);
            foreach (var fixture in fixtures)
            {
                ct.ThrowIfCancellationRequested();
                var path = Path.Combine(stage, fixture.Name);
                await WriteCsvAsync(path, fixture, ct);
                await using var bytes = File.OpenRead(path);
                var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(bytes, ct));
                files.Add(new(fixture.Name, fixture.SourceSystem, fixture.EntityKind,
                    fixture.SourceSystem switch { "TargetExport" => "evidenceOnly", "LegacyLms" => "sourceEvidence", _ => "sourceInput" },
                    "utf-8", fixture.Rows.Length, bytes.Length, hash));
            }

            var manifest = new MultiSourceScenarioManifest(Version, seed, "yyyy-MM-dd", files.Sum(file => file.LogicalRows),
                files.AsReadOnly(), Expectations());
            await using (var file = NewFile(Path.Combine(stage, ManifestName)))
                await JsonSerializer.SerializeAsync(file, manifest, Json, ct);

            ct.ThrowIfCancellationRequested();
            Directory.Move(stage, directory);
            return manifest;
        }
        finally
        {
            // Only known files in this invocation's new staging directory are candidates for cleanup.
            if (Directory.Exists(stage))
            {
                foreach (var fixture in fixtures)
                    File.Delete(Path.Combine(stage, fixture.Name));
                File.Delete(Path.Combine(stage, ManifestName));
                Directory.Delete(stage);
            }
        }
    }

    private static CsvFixture[] Fixtures(int seed)
    {
        var token = seed.ToString(CultureInfo.InvariantCulture);
        var a = "Synthetic learner A-" + token;
        var b = "Synthetic learner B-" + token;
        var c = "Synthetic learner C-" + token;
        var d = "Học viên D, \"mẫu\"-" + token;
        const string shared = "shared-mailbox@example.invalid";
        const string dMail = "learner-d@example.invalid";
        return
        [
            new(TmsLearner, "LegacyTms", "learner", "tms_id,emp_no,legal_name,usr_mail,st_cd,hire_date,source_version",
            [
                ["SHARED-001", "000001", a, shared, "1", "2024-01-15", "3"],
                ["SHARED-001", "000001", a, shared, "1", "2024-01-15", "3"],
                ["TMS-L-DIVERGENT", "000001", "Divergent synthetic name-" + token, shared, "1", "2024-01-15", "3"],
                ["TMS-L-002", "000002", b, shared, "1", "2024-01-15", "3"],
                ["TMS-L-003", "000003", c, "learner-c@example.invalid", "9", "2024-01-15", "3"],
                ["TMS-L-004", "000004", d, dMail, "1", "2024-02-10", "4"]
            ]),
            new(LmsLearner, "LegacyLms", "learner", "lms_id,emp_no,legal_name,usr_mail,st_cd,hire_date,source_version",
            [
                ["SHARED-001", "000002", b, shared, "1", "2024-01-15", "3"],
                ["LMS-L-001", "000001", a, shared, "1", "2024-01-15", "3"],
                ["LMS-L-004", "000004", d, dMail, "1", "2024-02-10", "4"]
            ]),
            new(TargetLearner, "TargetExport", "learner", "target_id,emp_no,legal_name,usr_mail,st_cd,hire_date,source_version",
            [
                ["SHARED-001", "000004", d, dMail, "1", "2024-02-10", "4"],
                ["NOVA-L-002", "000002", b, shared, "1", "2024-01-15", "4"]
            ]),
            new(TmsCourse, "LegacyTms", "course", "tms_id,course_code,course_revision,title,source_version",
            [
                ["SHARED-001", "000042", "01", "Synthetic safety fundamentals", "3"],
                ["TMS-C-002", "000042", "02", "Synthetic safety fundamentals revised", "4"],
                ["TMS-C-003", "000043", "01", "Synthetic data quality", "3"]
            ]),
            new(LmsCourse, "LegacyLms", "course", "lms_id,course_code,course_revision,title,source_version",
            [
                ["SHARED-001", "000042", "02", "Synthetic safety fundamentals revised", "4"],
                ["LMS-C-001", "000042", "01", "Synthetic safety fundamentals", "2"]
            ]),
            new(TargetCourse, "TargetExport", "course", "target_id,course_code,course_revision,title,source_version",
            [
                ["SHARED-001", "000042", "02", "Synthetic safety fundamentals revised", "4"],
                ["NOVA-C-001", "000042", "01", "Synthetic safety fundamentals", "2"]
            ]),
            new(TmsEnrollment, "LegacyTms", "enrollment", "tms_id,emp_no,course_code,course_revision,session_start_date,enrollment_status,source_version",
            [
                ["SHARED-001", "000004", "000042", "02", "2024-04-03", "Completed", "4"],
                ["TMS-E-AMB", "000004", "000042", "02", "03/04/2024", "Enrolled", "3"],
                ["TMS-E-MISSING", "000099", "000042", "02", "2024-05-01", "Enrolled", "3"],
                ["TMS-E-UNKNOWN", "000003", "000042", "02", "2024-05-01", "Enrolled", "3"],
                ["TMS-E-STALE", "000002", "000042", "01", "2024-06-01", "Completed", "3"]
            ]),
            new(LmsEnrollment, "LegacyLms", "enrollment", "lms_id,emp_no,course_code,course_revision,session_start_date,enrollment_status,source_version,progress_contract,intro_state,intro_version,assessment_state,assessment_version",
            [
                ["SHARED-001", "000004", "000042", "02", "2024-04-03", "Completed", "4", "synthetic-mandatory-v1", "Completed", "4", "Completed", "3"],
                ["LMS-E-STALE", "000002", "000042", "01", "2024-06-01", "InProgress", "4", "synthetic-mandatory-v1", "Completed", "4", "InProgress", "4"]
            ]),
            new(TargetEnrollment, "TargetExport", "enrollment", "target_id,emp_no,course_code,course_revision,session_start_date,enrollment_status,source_version",
            [
                ["SHARED-001", "000004", "000042", "02", "2024-04-03", "Completed", "4"],
                ["NOVA-E-STALE", "000002", "000042", "02", "2024-06-01", "InProgress", "4"]
            ])
        ];
    }

    // References are predetermined from the synthetic scenario, not derived from an app or a target run.
    // Row 1 is the header; records are addressed by logical CSV row rather than physical line.
    private static IReadOnlyList<MultiEntityFixtureExpectation> Expectations() =>
    [
        new("exact-duplicate", "Duplicate", "Same source identity and byte-equivalent record fields.", [new(TmsLearner, 2), new(TmsLearner, 3)]),
        new("divergent-learner", "Conflict", "Same employee number with incompatible legal name.", [new(TmsLearner, 2), new(TmsLearner, 4)]),
        new("shared-mailbox", "NoAutoLink", "Different employees share a mailbox; similarity is not identity.", [new(TmsLearner, 2), new(TmsLearner, 5)]),
        new("source-and-entity-overlap", "Distinct", "The same external ID and row number occur under different source and entity scopes.",
            [new(TmsLearner, 2), new(LmsLearner, 2), new(TargetLearner, 2), new(TmsCourse, 2), new(TmsEnrollment, 2)]),
        new("course-revisions", "Distinct", "Course code matches but revision is part of the natural key.", [new(TmsCourse, 2), new(TmsCourse, 3)]),
        new("ambiguous-session-date", "Hold", "Session date is not an explicit ISO calendar date.", [new(TmsEnrollment, 3)]),
        new("missing-parent", "Hold", "Referenced employee does not occur in any fixture source.", [new(TmsEnrollment, 4)]),
        new("unknown-parent", "Hold", "Referenced source learner has unmapped status code 9.", [new(TmsEnrollment, 5), new(TmsLearner, 6)]),
        new("independent-good-branch", "Comparable", "Independent enrollment fixture has matching parent references, source/target evidence and affirmative mandatory LMS module observations.",
            [new(TmsEnrollment, 2), new(LmsEnrollment, 2), new(TargetEnrollment, 2), new(TargetLearner, 2), new(TargetCourse, 2)]),
        new("disputed-enrollment-status", "Conflict", "TMS and LMS enrollment status disagree; no assumed completion.",
            [new(TmsEnrollment, 6), new(LmsEnrollment, 3)]),
        new("wrong-target-parent", "Mismatch", "Target evidence reports the same code but a different course revision.",
            [new(TmsEnrollment, 6), new(TargetEnrollment, 3), new(TargetCourse, 2), new(TargetCourse, 3)]),
        new("affirmative-mandatory-progress", "Comparable", "Fixed synthetic curriculum revision 02 has explicit completed Intro and Assessment observations with positive module versions; equal status alone is not proof.",
            [new(TmsEnrollment, 2), new(LmsEnrollment, 2), new(TmsCourse, 3)]),
        new("incomplete-mandatory-progress", "Hold", "Revision 01 is outside the fixed synthetic curriculum and its assessment remains incomplete; TMS/LMS status also disagrees.",
            [new(TmsEnrollment, 6), new(LmsEnrollment, 3), new(TmsCourse, 2)])
    ];

    private static async Task WriteCsvAsync(string path, CsvFixture fixture, CancellationToken ct)
    {
        await using var writer = new StreamWriter(NewFile(path), Utf8, bufferSize: 4096) { NewLine = "\n" };
        await writer.WriteLineAsync(fixture.Header.AsMemory(), ct);
        foreach (var row in fixture.Rows)
        {
            ct.ThrowIfCancellationRequested();
            var line = string.Join(',', row.Select(Quote));
            await writer.WriteLineAsync(line.AsMemory(), ct);
        }
    }

    private static string Quote(string value) => value.AsSpan().IndexOfAny(',', '"', '\n') < 0 && !value.Contains('\r', StringComparison.Ordinal)
        ? value
        : $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private static FileStream NewFile(string path) => new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096,
        FileOptions.Asynchronous | FileOptions.SequentialScan);

    private sealed record CsvFixture(string Name, string SourceSystem, string EntityKind, string Header, string[][] Rows);
}
