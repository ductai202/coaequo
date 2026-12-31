using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Coaequo.Modules.Sources.Contracts;
using Coaequo.Modules.Sources.Infrastructure;

namespace Coaequo.Modules.Sources.Application;

/// <summary>
/// Verifies the sealed typed-csv-v1 representation using the intake contract: schema order/hash,
/// positional cell presence, ordinal canonical row hash, and deterministic identity/version projection.
/// It does not re-read or authenticate raw CSV bytes, upstream records, or their original provenance.
/// A consistently recorded bad business value remains evidence for a later Hold, not a fabricated key.
/// </summary>
internal sealed class TypedSourceRowIntegrity(SourceDeclaration declaration,string[] orderedHeaders)
{
    internal static bool TryCreate(SealedSnapshot? snapshot,[NotNullWhen(true)] out TypedSourceRowIntegrity? integrity)
    {
        integrity=null;
        if(snapshot is null || SourceDeclaration.Parse(snapshot.SourceSystem,snapshot.EntityKind) is not { } source ||
           snapshot.ParserVersion!=CsvStream.ParserVersion || snapshot.ProjectionRevision!="typed-csv-v1" ||
           snapshot.SourceConnectionId is not { } connection || connection==Guid.Empty ||
           snapshot.Fields is null || snapshot.Fields.Count is <2 or >CsvStream.MaxFields ||
           snapshot.Fields.Any(x=>x is null))
            return false;
        var sorted=snapshot.Fields.OrderBy(x=>x.Ordinal).ToArray();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var headers=new string[sorted.Length];
        for(var i=0;i<sorted.Length;i++)
        {
            var field=sorted[i];
            if(field.Ordinal!=i || !ValidHeader(field.Name) || !names.Add(field.Name)) return false;
            headers[i]=field.Name;
        }
        if(EntityIdentityProjector.RequiredHeaders(source).Any(name=>!headers.Contains(name,StringComparer.Ordinal)) ||
           snapshot.SchemaDigest!=Sha256(JsonSerializer.SerializeToUtf8Bytes(headers,ImportJobHandler.Json)))
            return false;
        integrity=new(source,headers);
        return true;
    }

    internal bool IsConsistent(SourceRecordRef? row)
    {
        if(row is null || row.RowNumber<2 || row.RowNumber>ImportLimits.MaxRows+1 ||
           row.Fields is null || row.Fields.Count!=orderedHeaders.Length)
            return false;
        // Importer records every header, including trailing Missing. Do not accept case-folded or absent keys.
        if(!row.Fields.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(orderedHeaders))return false;
        var missing=false;
        foreach(var header in orderedHeaders)
        {
            if(!row.Fields.TryGetValue(header,out var value) || !ValidCell(value) ||
               (missing && value.Kind!=SourceValueKind.Missing))return false;
            if(value.Kind==SourceValueKind.Missing)missing=true;
        }

        // JSONB may reorder keys. Restore the exact ordinal ordering used in ImportJobHandler.Parse.
        var canonical=row.Fields.OrderBy(x=>x.Key,StringComparer.Ordinal)
            .ToDictionary(x=>x.Key,x=>x.Value,StringComparer.Ordinal);
        if(row.Hash!=Sha256(JsonSerializer.SerializeToUtf8Bytes(canonical,ImportJobHandler.Json)))return false;
        var projected=EntityIdentityProjector.Project(declaration,canonical);
        var versionText=canonical.GetValueOrDefault("source_version") is {Kind:SourceValueKind.Value} version
            ?version.Text:null;
        long? sourceVersion=long.TryParse(versionText,NumberStyles.None,CultureInfo.InvariantCulture,out var number) && number>0
            ?number:null;
        return row.ExternalId==projected.ExternalId && row.NaturalIdentity==projected.NaturalIdentity
            && row.IdentityProblem==projected.IdentityProblem && row.SourceVersion==sourceVersion;
    }

    // Typed persisted cells have exactly two properties in the importer contract. Deserialize explicitly so
    // absent/extra properties and a default enum value cannot silently become new valid source data.
    internal static Dictionary<string,SourceValue>? ParseStoredPayload(string json)
    {
        try
        {
            using var doc=JsonDocument.Parse(json);
            if(doc.RootElement.ValueKind!=JsonValueKind.Object)return null;
            var result=new Dictionary<string,SourceValue>(StringComparer.Ordinal);
            foreach(var property in doc.RootElement.EnumerateObject())
            {
                var cell=property.Value;
                if(result.Count>=CsvStream.MaxFields || cell.ValueKind!=JsonValueKind.Object ||
                    cell.EnumerateObject().Count()!=2 || !cell.TryGetProperty("kind",out var kind) ||
                    !cell.TryGetProperty("text",out var text) || kind.ValueKind!=JsonValueKind.Number ||
                    !kind.TryGetInt32(out var number) || !Enum.IsDefined((SourceValueKind)number) ||
                    text.ValueKind is not(JsonValueKind.Null or JsonValueKind.String))
                    return null;
                var value=new SourceValue((SourceValueKind)number,text.ValueKind==JsonValueKind.Null?null:text.GetString());
                if(!ValidCell(value) || !result.TryAdd(property.Name,value))return null;
            }
            return result;
        }
        catch(JsonException){return null;}
        catch(ArgumentException){return null;}
        catch(InvalidOperationException){return null;}
    }

    private static bool ValidHeader(string? name)=>name is {Length:>=1 and <=128} &&
        name==name.Trim() && Normalized(name) &&
        !name.Any(ch=>char.GetUnicodeCategory(ch) is UnicodeCategory.Control or UnicodeCategory.Format);

    private static bool ValidCell([NotNullWhen(true)] SourceValue? value)
    {
        if(value is null || !Enum.IsDefined(value.Kind))return false;
        if(value.Kind is SourceValueKind.Missing or SourceValueKind.Null)return value.Text is null;
        // Character length limits apply to pre-normalized CSV fields; the sealed representation
        // cannot reconstruct quote/escape overhead or the original Unicode length.
        return value.Text is { } text && Normalized(text)
            && !text.Any(ch=>ch=='\0' || (char.IsControl(ch) && ch is not ('\r' or '\n' or '\t')))
            && SourceValue.FromCell(text)==value;
    }
    private static bool Normalized(string text)
    {
        try{return text.IsNormalized(NormalizationForm.FormC);}
        catch(ArgumentException){return false;}
    }
    private static string Sha256(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
}
