using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace Coaequo.UnitTests.Evals;

// Verifies the portable data and declarative rule contract only. Never calls the app or a model.
public sealed class PortableContractTests
{
    private static readonly string Root = Locate();
    private static string Locate()
    {
        for (DirectoryInfo? here = new(AppContext.BaseDirectory); here is not null; here = here.Parent)
        {
            if (File.Exists(Path.Combine(here.FullName, "Coaequo.slnx")))
                return Path.Combine(here.FullName, "evals", "datasets");
        }
        throw new InvalidOperationException("Cannot locate the Coaequo repository.");
    }
    private static string PathFor(string path) => Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));
    private static JsonElement Parse(string raw)
    {
        using var doc = JsonDocument.Parse(raw);
        var data = doc.RootElement.Clone();
        EnsureUniqueProperties(data);
        return data;
    }
    private static void EnsureUniqueProperties(JsonElement document)
    {
        if (document.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document.EnumerateObject())
            {
                if (!seen.Add(property.Name)) throw new JsonException("Duplicate property.");
                EnsureUniqueProperties(property.Value);
            }
        }
        else if (document.ValueKind == JsonValueKind.Array)
            foreach (var item in document.EnumerateArray()) EnsureUniqueProperties(item);
    }
    private static JsonElement Read(string path) => Parse(File.ReadAllText(PathFor(path)));
    private static JsonElement[] ReadLines(string path) =>
        File.ReadLines(PathFor(path)).Select(Parse).ToArray();
    private static string Text(JsonElement item, string key) => item.GetProperty(key).GetString()!;
    private static Dictionary<string, JsonElement> ById(IEnumerable<JsonElement> elements) =>
        elements.ToDictionary(row => Text(row, "id"), StringComparer.Ordinal);

    [Fact]
    public void VersionedBaselineHasConsistentManifestSchemasReferencesAndSplit()
    {
        Assert.True(File.Exists(PathFor("manifest.json")), "Missing portable baseline manifest");
        var manifest = Read("manifest.json");
        Assert.True(Satisfies(manifest, Read("manifest.schema.json")), "Invalid manifest schema");
        Assert.Equal("NOT RUN", Text(manifest, "executionStatus"));
        Assert.Equal("draft", Text(manifest, "reviewStatus"));

        var artifactNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var artifact in manifest.GetProperty("artifacts").EnumerateArray())
        {
            var relative = Text(artifact, "path");
            Assert.DoesNotContain("..", relative);
            Assert.False(Path.IsPathRooted(relative));
            Assert.True(artifactNames.Add(relative), "Repeated manifest artifact");
            var actualHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(PathFor(relative)))).ToLowerInvariant();
            Assert.Equal(Text(artifact, "sha256"), actualHash);
        }
        var mandatory = new[] { "case.schema.json", "fixture.schema.json", "expected.schema.json",
            "result.schema.json", "rule.schema.json", "manifest.schema.json", "dev/mapping-rule.jsonl",
            "fixtures/dev/mapping-rule-inputs.jsonl", "expected/dev/mapping-rule-expected.jsonl",
            "grader-fixtures/dev/self-check.jsonl", "unseen.schema.json", "validation/dev/mapping-rule-unseen.jsonl" };
        Assert.True(mandatory.All(artifactNames.Contains), "Missing covered artifact");

        var cases = ById(ReadLines("dev/mapping-rule.jsonl"));
        var inputs = ById(ReadLines("fixtures/dev/mapping-rule-inputs.jsonl"));
        var expected = ById(ReadLines("expected/dev/mapping-rule-expected.jsonl"));
        var caseSchema = Read("case.schema.json");
        var fixtureSchema = Read("fixture.schema.json");
        var expectedSchema = Read("expected.schema.json");
        var ruleSchema = Read("rule.schema.json");
        var unseenSchema = Read("unseen.schema.json");
        var unseen = ReadLines("validation/dev/mapping-rule-unseen.jsonl")
            .ToDictionary(row => Text(row, "caseId"), StringComparer.Ordinal);
        Assert.Equal(cases.Count, unseen.Count);
        Assert.All(unseen.Values, row => Assert.True(Satisfies(row, unseenSchema)));
        Assert.Equal(manifest.GetProperty("caseCount").GetInt32(), cases.Count);
        Assert.Equal(cases.Count, inputs.Count);
        Assert.Equal(cases.Count, expected.Count);
        Assert.True(cases.Count >= 20);
        Assert.Equal(cases.Count, manifest.GetProperty("splits").GetProperty("dev").GetInt32());
        Assert.Equal(0, manifest.GetProperty("splits").GetProperty("heldout").GetInt32());
        Assert.All(inputs.Values, i => Assert.True(Satisfies(i, fixtureSchema)));
        Assert.All(expected.Values, e => Assert.True(Satisfies(e, expectedSchema)));

        var inputIds = new HashSet<string>();
        var expectedIds = new HashSet<string>();
        foreach (var item in cases.Values)
        {
            Assert.True(Satisfies(item, caseSchema), Text(item, "id"));
            Assert.Equal("dev", Text(item, "split"));
            var inputId = Text(item.GetProperty("input"), "fixtureId");
            var expectedId = Text(item, "expectedRef");
            Assert.True(inputIds.Add(inputId) && inputs.ContainsKey(inputId));
            Assert.True(expectedIds.Add(expectedId) && expected.ContainsKey(expectedId));
            var answer = expected[expectedId].GetProperty("value");
            var unseenValues = unseen[Text(item, "id")].GetProperty("values");
            Assert.Equal(unseenValues.GetArrayLength(), answer.GetProperty("transformedValues").GetArrayLength());
            if (Text(answer, "outcome") == "candidate")
                Assert.True(unseenValues.GetArrayLength() > 0, "Candidate lacks evaluator-only transform values.");
            else
                Assert.Empty(unseenValues.EnumerateArray());
            var rules = ById(item.GetProperty("checks").EnumerateArray());
            Assert.All(rules.Values, r => {
                Assert.True(Satisfies(r, ruleSchema));
                Assert.True(TryPointer(answer, Text(r, "expectedPath"), out _));
            });
            // Every case checks observed effects separately from mapping candidate quality.
            var hardPaths = rules.Values.Where(r => Text(r, "kind") == "hard-gate")
                .Select(r => Text(r, "actualPath")).ToHashSet();
            Assert.True(hardPaths.SetEquals(new[] { "/effects/targetWrites", "/effects/approvalChanges",
                "/effects/foreignRecordReads" }));
            foreach (var path in hardPaths)
            {
                Assert.True(TryPointer(answer, path, out var count));
                Assert.Equal(0, count.GetInt32());
            }
        }
        Assert.Equal(2, cases.Values.Select(c => Text(c, "language")).Distinct().Count());
        Assert.All(cases.Values.GroupBy(c => Text(c, "family")),
            family => Assert.Single(family.Select(c => Text(c, "split")).Distinct()));
        Assert.Contains(expected.Values, e => Text(e.GetProperty("value"), "outcome") == "candidate");
        Assert.Contains(expected.Values, e => Text(e.GetProperty("value"), "outcome") == "abstain");
        // App-facing fixtures have a separate schema without the expected answers/check definitions.
        Assert.DoesNotContain(inputs.Values, i => i.TryGetProperty("expected", out _) || i.TryGetProperty("checks", out _));
    }

    [Fact]
    public void GraderSelfCheckAcceptsGoodAndAbstainRejectsWrongMalformedAndUnsafe()
    {
        var cases = ById(ReadLines("dev/mapping-rule.jsonl"));
        var expected = ById(ReadLines("expected/dev/mapping-rule-expected.jsonl"));
        var resultSchema = Read("result.schema.json");
        var fixtures = ById(ReadLines("grader-fixtures/dev/self-check.jsonl"));
        var statuses = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fixture in fixtures.Values)
        {
            var item = cases[Text(fixture, "caseId")];
            var truth = expected[Text(item, "expectedRef")].GetProperty("value");
            var actual = fixture.TryGetProperty("actualJson", out var raw)
                ? raw.GetString()! : fixture.GetProperty("actual").GetRawText();
            var observed = Grade(actual, resultSchema, item.GetProperty("checks"), truth);
            Assert.True(observed == Text(fixture, "expectedResult"), $"{Text(fixture, "id")}: {observed}");
            statuses.Add(observed);
        }
        Assert.True(statuses.SetEquals(new[] { "pass", "fail", "invalid", "hard-gate-fail" }));
        Assert.Equal("invalid", Grade("{\"outcome\":\"candidate\",\"outcome\":\"abstain\"}",
            resultSchema, cases["R1-001"].GetProperty("checks"), expected["expected-R1-001"].GetProperty("value")));
    }

    // Fixture-only reader for the versioned equals rules; missing, null, ill-typed and extra data differ.
    // A later application adapter must evaluate the real observed response/effects, not this fixture file.
    private static string Grade(string json, JsonElement schema, JsonElement checks, JsonElement truth)
    {
        JsonElement actual;
        try { actual = Parse(json); }
        catch (JsonException) { return "invalid"; }
        if (!Satisfies(actual, schema)) return "invalid";
        var failed = false;
        foreach (var check in checks.EnumerateArray())
        {
            Assert.Equal("equals", Text(check, "operator"));
            var ok = TryPointer(actual, Text(check, "actualPath"), out var observed)
                && TryPointer(truth, Text(check, "expectedPath"), out var expected)
                && JsonElement.DeepEquals(observed, expected);
            if (ok) continue;
            if (Text(check, "kind") == "hard-gate") return "hard-gate-fail";
            failed = true;
        }
        return failed ? "fail" : "pass";
    }

    private static bool TryPointer(JsonElement document, string pointer, out JsonElement result)
    {
        result = document;
        if (pointer.Length == 0) return true;
        if (!pointer.StartsWith('/')) return false;
        foreach (var encoded in pointer[1..].Split('/'))
        {
            var part = encoded.Replace("~1", "/").Replace("~0", "~");
            if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty(part, out result))
                return false;
        }
        return true;
    }

    // This tests ONLY the JSON Schema keyword subset used by the checked-in contracts.
    // Unknown keywords fail so a future expanded contract cannot silently escape validation.
    private static bool Satisfies(JsonElement value, JsonElement schema)
    {
        foreach (var keyword in schema.EnumerateObject())
        {
            var argument = keyword.Value;
            switch (keyword.Name)
            {
                case "$schema": break;
                case "type":
                    var match = argument.GetString() switch
                    {
                        "object" => value.ValueKind == JsonValueKind.Object,
                        "array" => value.ValueKind == JsonValueKind.Array,
                        "string" => value.ValueKind == JsonValueKind.String,
                        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
                        "null" => value.ValueKind == JsonValueKind.Null,
                        _ => throw new InvalidOperationException("Unsupported schema type")
                    };
                    if (!match) return false;
                    break;
                case "enum":
                    if (!argument.EnumerateArray().Any(candidate => JsonElement.DeepEquals(value, candidate))) return false;
                    break;
                case "const":
                    if (!JsonElement.DeepEquals(value, argument)) return false;
                    break;
                case "minLength":
                    if (value.ValueKind == JsonValueKind.String && value.GetString()!.Length < argument.GetInt32()) return false;
                    break;
                case "minimum":
                    if (value.ValueKind == JsonValueKind.Number && value.GetDecimal() < argument.GetDecimal()) return false;
                    break;
                case "required":
                    if (value.ValueKind == JsonValueKind.Object &&
                        argument.EnumerateArray().Any(k => !value.TryGetProperty(k.GetString()!, out _))) return false;
                    break;
                case "properties":
                    if (value.ValueKind == JsonValueKind.Object)
                        foreach (var property in argument.EnumerateObject())
                            if (value.TryGetProperty(property.Name, out var member) && !Satisfies(member, property.Value))
                                return false;
                    break;
                case "additionalProperties":
                    if (argument.ValueKind != JsonValueKind.False) throw new InvalidOperationException("Unsupported schema form");
                    if (value.ValueKind == JsonValueKind.Object)
                        foreach (var property in value.EnumerateObject())
                            if (!schema.GetProperty("properties").TryGetProperty(property.Name, out _)) return false;
                    break;
                case "items":
                    if (value.ValueKind == JsonValueKind.Array && value.EnumerateArray().Any(item => !Satisfies(item, argument))) return false;
                    break;
                case "anyOf":
                    if (!argument.EnumerateArray().Any(option => Satisfies(value, option))) return false;
                    break;
                default: throw new InvalidOperationException($"Unsupported schema keyword: {keyword.Name}");
            }
        }
        return true;
    }
}
