using System.Security.Cryptography;
using System.Text.Json;

using Coaequo.Modules.Sources.Contracts;


namespace Coaequo.Modules.Review.Domain;

internal sealed record ConflictRecordKey(Guid SnapshotId,long RowNumber);
internal sealed record ConflictRecord(string EntityKind,string SourceSystem,Guid SourceConnectionId,Guid SnapshotId,
    long RowNumber,string RecordHash,string SnapshotHash,long SnapshotRevision,long? SourceVersion,string? NaturalIdentity,string? Payload);
internal sealed record ConflictClassification(string Reason,string Risk,bool CanKeepSeparate,string FieldCode,bool CandidateSharedSignal=false);

internal static class ConflictRules
{
    private static readonly char[] CandidateWhitespace="\u0009\u000A\u000B\u000C\u000D\u0020\u0085\u00A0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A\u2028\u2029\u202F\u205F\u3000".ToCharArray();
    // Only source-contained comparisons here. Target export rows are evidence, not authoritative target readback.
    // No heuristic creates a link. Actual target/owner/field evaluator integration belongs to typed validation.
    internal static ConflictClassification? Classify(ConflictRecord[] rows)
    {
        if(rows.Length is <2 or >20 || rows.Any(r=>r.NaturalIdentity is null) ||
           rows.Select(r=>r.EntityKind).Distinct().Count()!=1 ||
           !rows.Any(r=>r.SourceSystem is "LegacyTms" or "LegacyLms")) return null;
        var kind=rows[0].EntityKind;
        var identities=rows.Select(r=>r.NaturalIdentity).Distinct(StringComparer.Ordinal).ToArray();
        var values=rows.Select(r=>JsonSerializer.Deserialize<Dictionary<string,SourceValue>>(r.Payload!,new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidDataException("Source record object required.")).ToArray();
        string? Cell(int i,string field)=>values[i].GetValueOrDefault(field) is {Kind:SourceValueKind.Value,Text:{ } value}
            && !string.IsNullOrWhiteSpace(value)?value.Trim():null;
        bool Disagree(string field)=>Enumerable.Range(0,rows.Length).Select(i=>Cell(i,field))
            .Where(v=>v is not null).Distinct(StringComparer.OrdinalIgnoreCase).Count()>1;
        if(identities.Length==1)
        {
            if(kind=="learner" && Disagree("legal_name")) return new("learner_name_conflict","High",false,"legal_name");
            if(rows.GroupBy(r=>r.SourceConnectionId).Any(g=>g.Select(r=>r.RecordHash).Distinct().Skip(1).Any()))
                return new("duplicate_content_conflict","Review",false,"record_content");
            if(kind=="enrollment" && Disagree("enrollment_status")) return new("mandatory_progress_disagrees_or_unproven","High",false,"enrollment_status");
            if((kind=="course" && Disagree("title")) || (kind=="learner" && Disagree("st_cd")))
                return new("authority_versions_incomparable_or_not_newer","Review",false,kind=="course"?"title":"st_cd");
        }
        // All rows must be distinct canonical learner identities sharing one nonblank signal. Never group unrelated identities.
        if(kind=="learner" && identities.Length==rows.Length)
        {
            bool Shared(string field)
            {
                var cells=Enumerable.Range(0,rows.Length).Select(i=>Cell(i,field)).ToArray();
                return cells.All(v=>v is not null) && cells.Distinct(StringComparer.OrdinalIgnoreCase).Count()==1;
            }
            // Candidate-only normalization: explicit Unicode whitespace and ASCII case-folding.
            // Non-ASCII characters must match exactly. The existing classifier stays unchanged.
            string? CandidateCell(int i,string field)
            {
                if(values[i].GetValueOrDefault(field) is not {Kind:SourceValueKind.Value,Text:{ } raw}) return null;
                var trimmed=raw.Trim(CandidateWhitespace);
                return trimmed.Length==0?null:string.Concat(trimmed.Select(c=>c is >= 'A' and <= 'Z'?(char)(c+32):c));
            }
            bool CandidateShared(string field)
            {
                var cells=Enumerable.Range(0,rows.Length).Select(i=>CandidateCell(i,field)).ToArray();
                return cells.All(v=>v is not null) && cells.Distinct(StringComparer.Ordinal).Count()==1;
            }
            var candidate=CandidateShared("usr_mail")||CandidateShared("legal_name");
            if(Shared("usr_mail")) return new("similarity_requires_review","Review",true,"usr_mail",candidate);
            if(Shared("legal_name")) return new("similarity_requires_review","Review",true,"legal_name",candidate);
        }
        return null;
    }

    internal static string Digest<T>(T value)=>Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    internal static string Key(Guid ns,string kind,string reason,ConflictRecord[] rows)=>Digest(new
    {
        contract="conflict-key-v1",ns,kind,reason,
        identities=rows.Select(r=>r.NaturalIdentity).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()
    });
    internal static string EvidenceDigest(IEnumerable<ConflictRecord> rows)=>Digest(new
    {
        contract="conflict-evidence-v1",
        refs=rows.OrderBy(r=>r.SnapshotId).ThenBy(r=>r.RowNumber).Select(r=>new
        {
            r.EntityKind,r.SourceSystem,r.SourceConnectionId,r.SnapshotId,r.RowNumber,r.RecordHash,
            r.SnapshotHash,r.SnapshotRevision,r.SourceVersion,r.NaturalIdentity
        }).ToArray()
    });
    internal static bool ValidDigest(string? digest)=>digest is {Length:64} && digest.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
