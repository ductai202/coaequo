using System.Security.Cryptography;
using System.Text.Json;
using Coaequo.Modules.Review.Contracts;

namespace Coaequo.Modules.Review.Domain;

/// <summary>Versioned identity of a normalized business request; never authorization or a write grant.</summary>
internal static class BundleRequestIdentity
{
    internal static string Successor(Guid tenantId, Guid actorId, Guid predecessorId, BundleSuccessorRequest input, string reason) =>
        Hash(new
        {
            Contract = "coaequo-successor-request-v1", tenantId, actorId, predecessorId,
            input.ExpectedPlanVersion, input.RequestFingerprint,
            SelectedItems = input.SelectedItemIds.Order().ToArray(),
            input.PolicyRevisionId, input.PolicyRevision, input.PolicyDigest,
            Mappings = input.Mappings.OrderBy(m => m.SnapshotId).Select(m => new { m.SnapshotId, m.MappingId, m.MappingVersion }).ToArray(),
            Reason = reason
        });

    internal static string Renewal(Guid tenantId, Guid actorId, Guid priorApprovalId, BundleApprovalRenewInput input, string reason) =>
        Hash(new
        {
            Contract = "coaequo-renewal-request-v1", tenantId, actorId, priorApprovalId,
            input.ExpectedPlanVersion, input.ExpectedApprovalVersion, input.ContentHash, Reason = reason
        });

    private static string Hash<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
}
