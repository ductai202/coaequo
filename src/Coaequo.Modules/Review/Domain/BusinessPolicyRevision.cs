using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Coaequo.Modules.Review.Contracts;

namespace Coaequo.Modules.Review.Domain;

/// <summary>Only the reviewed synthetic BR fixture is configurable in S02. The threshold is explicit;
/// merge, deactivation and clear remain held independently of it.</summary>
public sealed record BusinessPolicyRevision(Guid TenantId,Guid Id,long Revision,string PolicyContract,
    int RecordThreshold,string ContentHash,Guid ActivatedBy,string ActivationReason,DateTime ActivatedAt)
{
    public const string SyntheticContract="synthetic-br-v1";
    public PolicyRevisionRef Pin=>new(Id,Revision,ContentHash);

    internal static string ComputeDigest(Guid tenant,long revision,int threshold)
    {
        var canonical=string.Concat("coaequo-business-policy-v1\n",tenant.ToString("D"),"\n",
            revision.ToString(CultureInfo.InvariantCulture),"\n",SyntheticContract,"\n",
            threshold.ToString(CultureInfo.InvariantCulture),"\n");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    internal bool IsVerified=>TenantId!=Guid.Empty && Id!=Guid.Empty && Revision>0
        && PolicyContract==SyntheticContract && RecordThreshold is >=1 and <=100000
        && ContentHash==ComputeDigest(TenantId,Revision,RecordThreshold);
}
