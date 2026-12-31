using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Coaequo.TargetSimulator;

internal sealed record TargetWrite(string Identity, string Key, long? ExpectedVersion, string PayloadJson, string PayloadDigest)
{
    public string Operation => ExpectedVersion is null ? "create" : "update";
}

internal sealed record TargetReceipt(Guid CanonicalNamespaceId, string Identity, string TargetId, long TargetVersion,
    string PayloadDigest, long? ExpectedVersion, string Operation, string EffectKey);

internal sealed record TargetRecord(string TargetId, long TargetVersion, string PayloadDigest, JsonElement Fields,
    string Operation, long? ExpectedVersion, string? EffectKey);

internal sealed record TargetLookup(Guid CanonicalNamespaceId, string Identity, string Proof, bool ProvesNoPendingCommit,
    bool FencesOldDispatchers, IReadOnlyList<TargetRecord> Records);

internal sealed record TargetStats(long Dispatches, long Effects, long Records);
internal sealed record TargetCapabilities(Guid CanonicalNamespaceId, string IdentityContractRevision,
    bool SupportsIdempotency, int IdempotencyRetentionSeconds, bool AtomicPreconditions, bool AbsenceProvesNoInFlight);

internal static class TargetWire
{
    public const int MaximumPayloadBytes = 16_384;
    public const string IdentityRevision = "sim-learner-v1";
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private static readonly HashSet<string> ProtectedFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "displayName", "display_name", "language", "preferences", "loginEmail", "login_email", "email"
    };

    public static bool IsRouteSlug(string value) =>
        value.Length is >= 1 and <= 48 && IsLowerAlphaNumeric(value[0])
        && value.All(character => IsLowerAlphaNumeric(character) || character == '-');

    public static bool IsCanonicalIdentity(string value) =>
        value.Length is >= 1 and <= 128 && IsUpperAlphaNumeric(value[0])
        && value.All(character => IsUpperAlphaNumeric(character) || character is '-' or '_' or '.');

    public static bool IsTokenCharacter(char character) =>
        char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.';

    private static bool IsUpperAlphaNumeric(char c) => char.IsAsciiDigit(c) || char.IsAsciiLetterUpper(c);
    private static bool IsLowerAlphaNumeric(char c) => char.IsAsciiDigit(c) || char.IsAsciiLetterLower(c);

    public static async Task<(TargetWrite? Write, int Status, string? Code)> ParseWriteAsync(HttpRequest request, string identity,
        CancellationToken ct)
    {
        if (!IsCanonicalIdentity(identity))
            return (null, 400, "invalid_identity");
        var effectKey = request.Headers["X-Effect-Key"];
        if (effectKey.Count != 1 || effectKey.ToString() is not { Length: >= 1 and <= 128 } key || !key.All(IsTokenCharacter))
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
                || !long.TryParse(header.AsSpan(1, header.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
                || version <= 0)
                return (null, 400, "invalid_precondition");
            expected = version;
        }
        else if (!(ifNoneMatch.Count == 1 && ifNoneMatch[0] == "*" && ifMatch.Count == 0))
        {
            return (null, 400, "invalid_precondition");
        }

        if (!request.HasJsonContentType())
            return (null, 415, "json_required");
        if (request.ContentLength > MaximumPayloadBytes)
            return (null, 413, "payload_too_large");

        var bytes = new byte[MaximumPayloadBytes + 1];
        var length = 0;
        while (length < bytes.Length)
        {
            var count = await request.Body.ReadAsync(bytes.AsMemory(length), ct);
            if (count == 0)
                break;
            length += count;
        }
        if (length > MaximumPayloadBytes)
            return (null, 413, "payload_too_large");

        try
        {
            var json = StrictUtf8.GetString(bytes, 0, length);
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return (null, 400, "learner_object_required");

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Name.Length is 0 or > 64 || property.Name.Contains('\0', StringComparison.Ordinal)
                    || !names.Add(property.Name) || names.Count > 32 || ProtectedFields.Contains(property.Name)
                    || property.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                    return (null, 400, "invalid_learner_fields");
                if (property.Value.ValueKind == JsonValueKind.String
                    && property.Value.GetString() is { } value && value.Contains('\0', StringComparison.Ordinal))
                    return (null, 400, "invalid_learner_fields");
                if (property.Value.ValueKind == JsonValueKind.Number
                    && !property.Value.TryGetDecimal(out _))
                    return (null, 400, "invalid_learner_number");
                if (property.Name.Equals("employeeNumber", StringComparison.OrdinalIgnoreCase)
                    && !(property.Name == "employeeNumber" && property.Value.ValueKind == JsonValueKind.String
                        && property.Value.GetString() == identity))
                    return (null, 400, "identity_mismatch");
            }
            if (names.Count == 0)
                return (null, 400, "learner_fields_required");

            var digest = Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan(0, length)));
            return (new TargetWrite(identity, key, expected, json, digest), 200, null);
        }
        catch (Exception exception) when (exception is JsonException or DecoderFallbackException or InvalidOperationException)
        {
            return (null, 400, "invalid_json");
        }
    }
}
