using System.Security.Cryptography;
using System.Text;

namespace Coaequo.Modules.Execution.Domain;

public static class ExecutionSafety
{
    public static string? CanonicalIdentity(string? input)
    {
        var trimmed = input?.Trim();
        if (trimmed is null || trimmed.Length is < 1 or > 128 ||
            trimmed.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.')))
        {
            return null;
        }
        return trimmed.ToUpperInvariant();
    }

    public static bool ApprovalCurrent(ApprovalCheck check) =>
        check.Requester != Guid.Empty && check.Reviewer != Guid.Empty && check.Requester != check.Reviewer
        && !string.IsNullOrWhiteSpace(check.StoredHash)
        && string.Equals(check.StoredHash,check.RequiredHash,StringComparison.Ordinal)
        && check.ExpiresAt>check.Now && check.ReviewerCurrent && check.TargetContractCurrent;

    public static bool CanReleaseObserved(EffectProof proof) =>
        proof.ExactApplied && ((proof.VerifiedAtomicPrecondition && proof.PreconditionConsumed)
            || (proof.AuthoritativeNoPendingCommit && proof.OldDispatchersFenced));

    public static string Digest(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static string Digest(string text) => Digest(Encoding.UTF8.GetBytes(text));
}

public sealed record ApprovalCheck(Guid Requester,Guid Reviewer,string StoredHash,string RequiredHash,
    DateTimeOffset ExpiresAt,DateTimeOffset Now,bool ReviewerCurrent,bool TargetContractCurrent);
public sealed record EffectProof(bool ExactApplied,bool VerifiedAtomicPrecondition,bool PreconditionConsumed,
    bool AuthoritativeNoPendingCommit,bool OldDispatchersFenced);
