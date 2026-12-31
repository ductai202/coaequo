using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Coaequo.TargetSimulator;

internal enum TargetMode { Idempotent, NonIdempotent }

internal sealed record TargetNamespace(string Slug, Guid Id, TargetMode Mode, byte[] TokenHash)
{
    public bool SupportsIdempotency => Mode == TargetMode.Idempotent;
}

internal sealed record SimulatorOptions(string ConnectionString, int IdempotencyRetentionSeconds,
    IReadOnlyDictionary<string, TargetNamespace> Namespaces, byte[]? FaultTokenHash)
{
    public static SimulatorOptions Bind(IConfiguration configuration, IHostEnvironment environment)
    {
        var section = configuration.GetSection("TargetSimulator");
        var connectionString = section["ConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("A dedicated synthetic TargetSimulator:ConnectionString is required.");

        var retention = 86_400;
        if (section["IdempotencyRetentionSeconds"] is { } rawRetention
            && (!int.TryParse(rawRetention, NumberStyles.None, CultureInfo.InvariantCulture, out retention)
                || retention is < 1 or > 604_800))
            throw new InvalidOperationException("Target simulator retention seconds must be from 1 to 604800.");

        var namespaces = new Dictionary<string, TargetNamespace>(StringComparer.Ordinal);
        var physicalIds = new Dictionary<Guid, TargetMode>();
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in section.GetSection("Namespaces").GetChildren())
        {
            var mode = entry["Mode"] switch
            {
                null or "Idempotent" => TargetMode.Idempotent,
                "NonIdempotent" => TargetMode.NonIdempotent,
                _ => throw new InvalidOperationException("Unknown target simulator mode.")
            };
            if (!TargetWire.IsRouteSlug(entry.Key) || !Guid.TryParse(entry["PhysicalNamespaceId"], out var id) || id == Guid.Empty)
                throw new InvalidOperationException("Each simulator namespace needs a canonical route and stable, non-empty physical UUID.");
            if (physicalIds.TryGetValue(id, out var oldMode) && oldMode != mode)
                throw new InvalidOperationException("Aliases to the same simulator physical namespace must use the same mode.");
            physicalIds[id] = mode;

            var token = ValidateToken(entry["AccessToken"]);
            if (!tokens.Add(token))
                throw new InvalidOperationException("Simulator namespace tokens must be distinct.");
            namespaces.Add(entry.Key, new TargetNamespace(entry.Key, id, mode, HashToken(token)));
        }

        if (namespaces.Count is 0 or > 32)
            throw new InvalidOperationException("Configure between 1 and 32 synthetic target simulator routes.");
        byte[]? faultTokenHash = null;
        if (section.GetValue<bool>("EnableFaultControls"))
        {
            if (!(environment.IsDevelopment() || environment.IsEnvironment("Testing")))
                throw new InvalidOperationException("Target simulator fault controls are limited to Development or Testing.");
            var faultToken = ValidateToken(section["FaultControlToken"]);
            if (!tokens.Add(faultToken))
                throw new InvalidOperationException("Fault controls require a separate token.");
            faultTokenHash = HashToken(faultToken);
        }

        return new SimulatorOptions(connectionString, retention, namespaces, faultTokenHash);
    }

    public TargetNamespace? Authorize(HttpRequest request, string slug) =>
        Namespaces.TryGetValue(slug, out var ns) && MatchesToken(request, ns.TokenHash) ? ns : null;

    public static bool MatchesToken(HttpRequest request, byte[] hash) =>
        request.Headers.Authorization.Count == 1
        && AuthenticationHeaderValue.TryParse(request.Headers.Authorization.ToString(), out var auth)
        && auth.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
        && auth.Parameter is { Length: >= 16 and <= 256 } token
        && CryptographicOperations.FixedTimeEquals(HashToken(token), hash);

    private static string ValidateToken(string? value) =>
        value is { Length: >= 16 and <= 256 } && value.All(TargetWire.IsTokenCharacter)
            ? value
            : throw new InvalidOperationException("A simulator token must be 16–256 token characters.");
    private static byte[] HashToken(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}
