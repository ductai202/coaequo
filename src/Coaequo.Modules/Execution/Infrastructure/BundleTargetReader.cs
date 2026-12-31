using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Coaequo.Modules.Execution.Contracts;

namespace Coaequo.Modules.Execution.Infrastructure;

/// <summary>Reads the same V1 learner authority plus strict typed V2 course/enrollment endpoints.</summary>
internal sealed class BundleTargetReader(SimulatorTransport transport,ITargetOutcomeReader learner):IBundleTargetReader
{
    public async Task<BundleTargetCapability> GetCapabilityAsync(Guid tenantId,string alias,CancellationToken ct)
    {
        var v1=await learner.GetCapabilityAsync(tenantId,alias,ct);
        var binding=transport.Bind(tenantId,alias);
        var typed=await ReadAsync<TypedTargetCapability>(binding,"capabilities",ct);
        if(typed.CanonicalNamespaceId!=binding.CanonicalNamespaceId || typed.CanonicalNamespaceId!=v1.CanonicalNamespaceId
            || typed.IdentityContractRevision!="sim-typed-v2" || typed.IdempotencyRetentionSeconds<0
            || typed.WritableEntityKinds is null || typed.WritableEntityKinds.Length>2
            || typed.WritableEntityKinds.Distinct(StringComparer.Ordinal).Count()!=typed.WritableEntityKinds.Length
            || typed.WritableEntityKinds.Any(k=>k is not("course" or "enrollment")))
            throw new TargetUnavailableException("target_contract_mismatch");
        return new(v1,typed);
    }
    public async Task<BundleTargetLookup> LookupAsync(Guid tenantId,string alias,Guid namespaceId,string kind,string identity,CancellationToken ct)
    {
        if(kind=="learner")
        {
            var found=await learner.LookupAsync(tenantId,alias,namespaceId,identity,ct);
            ValidateRecords(found.Records);
            return new(found.CanonicalNamespaceId,kind,found.Identity,found.Proof,found.ProvesNoPendingCommit,found.FencesOldDispatchers,found.Records);
        }
        var binding=transport.Bind(tenantId,alias);
        if(kind is not("course" or "enrollment") || binding.CanonicalNamespaceId!=namespaceId
           || identity.Length!=64 || identity.Any(c=>c is not(>= '0' and <= '9' or >= 'A' and <= 'F')))
            throw new TargetUnavailableException("target_identity_contract_mismatch");
        var typed=await ReadAsync<BundleTargetLookup>(binding,"entities/"+kind+"/"+identity,ct);
        if(typed.CanonicalNamespaceId!=namespaceId || typed.EntityKind!=kind || typed.Identity!=identity ||
            typed.Proof is not("found" or "absentAtRead" or "inconclusive" or "duplicate") || typed.Records is null
            || typed.Records.Count>32 || (typed.Proof=="found" && typed.Records.Count!=1) ||
            (typed.Proof=="absentAtRead" && typed.Records.Count!=0))
            throw new TargetUnavailableException("target_lookup_contract_mismatch");
        ValidateRecords(typed.Records);
        return typed;
    }
    private static void ValidateRecords(IReadOnlyList<TargetRecord> records)
    {
        if(records.Any(r=>r is null || !long.TryParse(r.TargetId,NumberStyles.None,CultureInfo.InvariantCulture,out var n)
           || n<=0 || n.ToString(CultureInfo.InvariantCulture)!=r.TargetId || r.TargetVersion<=0 ||
           r.Fields.ValueKind!=JsonValueKind.Object || r.PayloadDigest is not {Length:64} ||
           r.PayloadDigest.Any(c=>c is not(>= '0' and <= '9' or >= 'a' and <= 'f'))))
            throw new TargetUnavailableException("target_record_unverified");
    }
    private async Task<T> ReadAsync<T>(TargetBinding binding,string path,CancellationToken ct) where T:class
    {
        try
        {
            using var response=await transport.RequestAsync(binding,HttpMethod.Get,path,null,ct,"v2");
            if(!response.IsSuccessStatusCode) throw new TargetUnavailableException("typed_target_unavailable");
            return await response.Content.ReadFromJsonAsync<T>(ct)??throw new TargetUnavailableException("typed_target_unverified");
        }
        catch(Exception e) when(e is HttpRequestException or JsonException or OperationCanceledException && !ct.IsCancellationRequested)
        {throw new TargetUnavailableException("typed_target_unavailable");}
    }
}
