using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Coaequo.TargetSimulator;

internal sealed record TypedParent(Guid CanonicalNamespaceId, string Identity, long TargetId, long TargetVersion);

internal sealed record TypedTargetWrite(string EntityKind, TargetWrite Intent,
    TypedParent? Learner = null, TypedParent? Course = null);

internal sealed record TypedTargetReceipt(Guid CanonicalNamespaceId, string EntityKind, string Identity,
    string TargetId, long TargetVersion, string PayloadDigest, long? ExpectedVersion, string Operation, string EffectKey);

internal sealed record TypedTargetLookup(Guid CanonicalNamespaceId, string EntityKind, string Identity, string Proof,
    bool ProvesNoPendingCommit, bool FencesOldDispatchers, IReadOnlyList<TargetRecord> Records);

internal static class TypedTargetWire
{
    public const string IdentityRevision = "sim-typed-v2";
    public const string Course = "course";
    public const string Enrollment = "enrollment";

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    internal static bool IsEntityKind(string kind) => kind is Course or Enrollment;

    internal static bool IsCanonicalIdentity(string identity) =>
        identity.Length == 64 && identity.All(c => char.IsAsciiDigit(c) || c is >= 'A' and <= 'F');

    internal static async Task<(TypedTargetWrite? Write, int Status, string? Code)> ParseAsync(
        HttpRequest request, string kind, string identity, CancellationToken ct)
    {
        if (!IsEntityKind(kind))
            return (null, 404, "entity_kind_not_found");
        if (!IsCanonicalIdentity(identity))
            return (null, 400, "invalid_identity");

        var effectKey = request.Headers["X-Effect-Key"];
        if (effectKey.Count != 1 || effectKey.ToString() is not { Length: >= 1 and <= 128 } key
            || !key.All(TargetWire.IsTokenCharacter))
            return (null, 400, "invalid_effect_key");

        var ifNoneMatch = request.Headers.IfNoneMatch;
        var ifMatch = request.Headers.IfMatch;
        long? expected = null;
        if (ifMatch.Count == 0 && ifNoneMatch.Count == 0)
            return (null, 428, "precondition_required");
        if (ifNoneMatch.Count == 0 && ifMatch.Count == 1)
        {
            var header = ifMatch.ToString();
            if (header.Length < 3 || header[0] != '"' || header[^1] != '"'
                || !long.TryParse(header.AsSpan(1, header.Length - 2), NumberStyles.None,
                    CultureInfo.InvariantCulture, out var version) || version <= 0)
                return (null, 400, "invalid_precondition");
            expected = version;
        }
        else if (!(ifNoneMatch.Count == 1 && ifNoneMatch[0] == "*" && ifMatch.Count == 0))
            return (null, 400, "invalid_precondition");

        if (!request.HasJsonContentType())
            return (null, 415, "json_required");
        if (request.ContentLength > TargetWire.MaximumPayloadBytes)
            return (null, 413, "payload_too_large");
        var bytes = new byte[TargetWire.MaximumPayloadBytes + 1];
        var length = 0;
        while (length < bytes.Length)
        {
            var count = await request.Body.ReadAsync(bytes.AsMemory(length), ct);
            if (count == 0)
                break;
            length += count;
        }
        if (length > TargetWire.MaximumPayloadBytes)
            return (null, 413, "payload_too_large");

        try
        {
            var json = StrictUtf8.GetString(bytes, 0, length);
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            TypedParent? learner = null;
            TypedParent? course = null;
            string canonical;
            if (kind == Course)
            {
                if (!ExactFields(root, "courseCode", "courseRevision", "title", "sourceVersion")
                    || ReadComponent(root.GetProperty("courseCode")) is not { } code
                    || ReadComponent(root.GetProperty("courseRevision")) is not { } revision
                    || !ValidTitle(root.GetProperty("title"))
                    || !PositiveNumber(root.GetProperty("sourceVersion"), out _))
                    return (null, 400, "invalid_course_fields");
                canonical = Compose("coaequo-course-v1", code, revision);
            }
            else
            {
                if (!ExactFields(root, "learner", "course", "sessionStartDate", "enrollmentStatus", "sourceVersion")
                    || !PositiveNumber(root.GetProperty("sourceVersion"), out _)
                    || root.GetProperty("enrollmentStatus") is not { ValueKind: JsonValueKind.String } status
                    || status.GetString() is not ("Enrolled" or "InProgress" or "Completed"))
                    return (null, 400, "invalid_enrollment_fields");
                learner = ReadParent(root.GetProperty("learner"), TargetWire.IsCanonicalIdentity);
                course = ReadParent(root.GetProperty("course"), IsCanonicalIdentity);
                if (learner is null || course is null)
                    return (null, 400, "invalid_parent_reference");
                var dateElement = root.GetProperty("sessionStartDate");
                if (dateElement.ValueKind != JsonValueKind.String || dateElement.GetString() is not { Length: 10 } date
                    || !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                    || parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) != date)
                    return (null, 400, "invalid_session_date");
                canonical = Compose("coaequo-enrollment-v1", learner.Identity, course.Identity, date);
            }

            if (!string.Equals(canonical, identity, StringComparison.Ordinal))
                return (null, 400, "identity_mismatch");
            var digest = Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan(0, length)));
            return (new TypedTargetWrite(kind, new TargetWrite(identity, key, expected, json, digest), learner, course), 200, null);
        }
        catch (Exception exception) when (exception is JsonException or DecoderFallbackException or InvalidOperationException)
        {
            return (null, 400, "invalid_json");
        }
    }

    private static bool ExactFields(JsonElement value, params string[] required)
    {
        if (value.ValueKind != JsonValueKind.Object)
            return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in value.EnumerateObject())
        {
            if (!required.Contains(field.Name, StringComparer.Ordinal) || !seen.Add(field.Name))
                return false;
        }
        return seen.Count == required.Length;
    }

    private static string? ReadComponent(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } raw)
            return null;
        var normalized = raw.Trim();
        if (normalized.Length == 0 || normalized.Length > 128 || !char.IsAsciiLetterOrDigit(normalized[0])
            || !normalized.All(TargetWire.IsTokenCharacter))
            return null;
        return normalized.ToUpperInvariant();
    }

    private static bool ValidTitle(JsonElement title) =>
        title.ValueKind == JsonValueKind.String && title.GetString() is { Length: > 0 and <= 512 } text
        && !string.IsNullOrWhiteSpace(text) && !text.Contains('\0');

    private static bool PositiveNumber(JsonElement value, out long number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out number) && number > 0;
    }

    private static TypedParent? ReadParent(JsonElement value, Func<string, bool> validateIdentity)
    {
        if (!ExactFields(value, "canonicalNamespaceId", "identity", "targetId", "targetVersion")
            || value.GetProperty("identity") is not { ValueKind: JsonValueKind.String } identityElement
            || identityElement.GetString() is not { } identity || !validateIdentity(identity)
            || value.GetProperty("canonicalNamespaceId") is not { ValueKind: JsonValueKind.String } nsElement
            || !nsElement.TryGetGuid(out var ns) || ns == Guid.Empty
            || value.GetProperty("targetId") is not { ValueKind: JsonValueKind.String } idElement
            || idElement.GetString() is not { Length: > 0 and <= 19 } id
            || !long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var targetId)
            || targetId <= 0 || targetId.ToString(CultureInfo.InvariantCulture) != id
            || !PositiveNumber(value.GetProperty("targetVersion"), out var targetVersion))
            return null;
        return new TypedParent(ns, identity, targetId, targetVersion);
    }

    private static string Compose(string prefix, params string[] values) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prefix + "\n" +
            string.Concat(values.Select(value => value.Length.ToString(CultureInfo.InvariantCulture) + ":" + value)))));
}
