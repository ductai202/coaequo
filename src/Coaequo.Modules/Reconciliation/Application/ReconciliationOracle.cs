using System.Text.Json;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Execution.Domain;

namespace Coaequo.Modules.Reconciliation.Application;

public static class ReconciliationOracle
{
    public static (string State,string Reason) Compare(string itemState,byte[]? payload,string? digest,
        string? targetId,long? targetVersion,TargetLookup? outcome)
    {
        if (itemState is "Unknown" or "Sending" or "Pending") return ("Unknown","effect_unproven");
        if (itemState is "Held" or "Rejected") return ("Held","not_applied");
        if (itemState=="Duplicate") return ("Deduplicated","exact_duplicate_source_row");
        if (payload is null || digest is null || ExecutionSafety.Digest(payload)!=digest)
            return ("Unknown","expected_payload_invalid");
        if (outcome is null || outcome.Proof=="inconclusive") return ("Unknown","target_observation_unproven");
        if (outcome.Proof=="duplicate" || outcome.Records.Count>1) return ("Duplicate","multiple_target_identities");
        if (outcome.Proof=="absentAtRead" && outcome.Records.Count==0) return ("Missing","approved_identity_not_found");
        if (outcome.Proof!="found" || outcome.Records.Count!=1) return ("Unknown","target_observation_unproven");

        var record=outcome.Records[0];
        if (record.TargetId!=targetId) return ("Changed","target_identity_changed");
        if (record.TargetVersion!=targetVersion) return ("Changed","target_version_changed");
        using var expected=JsonDocument.Parse(payload);
        if (record.Fields.ValueKind!=JsonValueKind.Object ||
            expected.RootElement.EnumerateObject().Any(field=> !record.Fields.TryGetProperty(field.Name,out var found) ||
                !JsonElement.DeepEquals(field.Value,found))) return ("Changed","mapped_value_mismatch");
        return ("Matched","identity_version_values_verified");
    }
}
