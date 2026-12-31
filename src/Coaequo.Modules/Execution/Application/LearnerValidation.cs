using System.Globalization;
using System.Text;
using System.Text.Json;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Execution.Domain;
using Coaequo.Modules.Mapping.Application;
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.Modules.Execution.Application;

public sealed partial class PlanService
{
    private async Task<ValidatedItem> BuildItemAsync(PlanRow plan,MappingVersion mapping,SourceRecordRef row,
        Guid tenant,CancellationToken ct)
    {
        var sourceText=row.Field("tms_id").Text?.Trim();
        var stableSource=ExecutionSafety.CanonicalIdentity(sourceText) is not null ? sourceText : null;
        var projected=TransformExecutor.Transform(mapping,row);
        var rawIdentity=projected.FirstOrDefault(f=>f.TargetField=="employeeNumber")?.Value as string;
        var identity=ExecutionSafety.CanonicalIdentity(rawIdentity);
        ValidatedItem Hold(string reason) => new(row.RowNumber,row.Hash,identity,null,null,"none",null,"Held",reason,null,null,stableSource);

        if (string.IsNullOrWhiteSpace(stableSource) || identity is null) return Hold("identity_unresolved");
        if (projected.Any(f=>!f.Succeeded)) return Hold("mapping_incomplete");
        if (!long.TryParse(row.Field("source_version").Text,NumberStyles.None,CultureInfo.InvariantCulture,out var sourceVersion) || sourceVersion<1)
        {
            return Hold("source_version_unreliable");
        }

        var payload=new SortedDictionary<string,object?>(StringComparer.Ordinal)
        {
            ["employeeNumber"]=identity,["sourceVersion"]=sourceVersion
        };
        foreach (var field in projected)
        {
            if (field.TargetField is "legalName" or "status" or "hireDate" && field.Presence==SourceValueKind.Value)
            {
                payload[field.TargetField]=field.Value;
            }
            else if (field.TargetField=="loginEmail" && field.Presence==SourceValueKind.Value)
            {
                return Hold("login_email_authority_unverified");
            }
        }
        if (payload.GetValueOrDefault("legalName") is not string name || string.IsNullOrWhiteSpace(name) ||
            payload.GetValueOrDefault("status") is not string status || status is not ("Active" or "Inactive" or "On leave"))
        {
            return Hold("required_target_fields_unresolved");
        }
        var bytes=JsonSerializer.SerializeToUtf8Bytes(payload);
        var digest=ExecutionSafety.Digest(bytes);
        if (bytes.Length>32*1024) return Hold("approved_payload_too_large");

        TargetLookup lookup;
        try
        {
            lookup=await target.LookupAsync(tenant,plan.TargetNamespace,plan.NamespaceId,identity,ct);
        }
        catch(TargetUnavailableException)
        {
            return Hold("target_lookup_unavailable");
        }
        if (lookup.Proof=="absentAtRead" && lookup.Records.Count==0)
        {
            return new(row.RowNumber,row.Hash,identity,bytes,digest,"create",null,"Pending",null,null,null,stableSource);
        }
        if (lookup.Proof!="found" || lookup.Records.Count!=1) return Hold("target_identity_conflict");
        var existing=lookup.Records[0];
        if (!existing.Fields.TryGetProperty("employeeNumber",out var targetId) ||
            targetId.ValueKind!=JsonValueKind.String || targetId.GetString()!=identity ||
            !existing.Fields.TryGetProperty("legalName",out var targetName) ||
            targetName.ValueKind!=JsonValueKind.String ||
            !string.Equals(Normalize(name),Normalize(targetName.GetString()??""),StringComparison.OrdinalIgnoreCase))
        {
            return Hold("target_identity_conflict");
        }
        var same=payload.All(p=>existing.Fields.TryGetProperty(p.Key,out var found) &&
            JsonElement.DeepEquals(found,JsonSerializer.SerializeToElement(p.Value)));
        if (same)
        {
            return new(row.RowNumber,row.Hash,identity,bytes,digest,"none",existing.TargetVersion,
                "Unchanged",null,existing.TargetId,existing.TargetVersion,stableSource);
        }
        if (!existing.Fields.TryGetProperty("sourceVersion",out var old) || old.ValueKind!=JsonValueKind.Number ||
            !old.TryGetInt64(out var priorVersion) || priorVersion>=sourceVersion)
        {
            return Hold("target_version_unreliable_or_newer");
        }
        return new(row.RowNumber,row.Hash,identity,bytes,digest,"update",existing.TargetVersion,
            "Pending",null,existing.TargetId,existing.TargetVersion,stableSource);
    }

    private static string Normalize(string text) => text.Trim().Normalize(NormalizationForm.FormC);
}
