using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.Modules.Sources.Application;

/// <summary>Read-only typed natural key projection. An unresolved key is preserved as evidence, not made writable.</summary>
internal static class EntityIdentityProjector
{
    internal static IReadOnlyList<string> RequiredHeaders(SourceDeclaration source) => source.Kind switch
    {
        EntityKind.Learner => [source.ExternalIdField, "emp_no"],
        EntityKind.Course => [source.ExternalIdField, "course_code", "course_revision"],
        EntityKind.Enrollment => [source.ExternalIdField, "emp_no", "course_code", "course_revision", "session_start_date"],
        _ => throw new InvalidOperationException("Unsupported entity kind.")
    };

    internal static Projection Project(SourceDeclaration source, IReadOnlyDictionary<string, SourceValue> cells)
    {
        var external = Cell(cells, source.ExternalIdField);
        if (!ValidToken(external))
            return new(null, null, "source_external_id_invalid");

        var learner = Normalize(Cell(cells, "emp_no"));
        if (source.Kind == EntityKind.Learner)
            return new(external, learner, learner is null ? "natural_identity_invalid" : null);
        var code = Normalize(Cell(cells, "course_code"));
        var revision = Normalize(Cell(cells, "course_revision"));
        if (code is null || revision is null)
            return new(external, null, "natural_identity_invalid");

        var course = Digest("coaequo-course-v1", code, revision);
        if (source.Kind == EntityKind.Course)
            return new(external, course, null);
        if (learner is null)
            return new(external, null, "natural_identity_invalid");

        var sessionDate = Cell(cells, "session_start_date");
        if (sessionDate is not { Length: 10 } ||
            !DateOnly.TryParseExact(sessionDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
            !string.Equals(sessionDate, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.Ordinal))
        {
            return new(external, null, "session_date_ambiguous");
        }
        return new(external, Digest("coaequo-enrollment-v1", learner, course, sessionDate), null);
    }

    internal static (string LearnerIdentity,string CourseIdentity)? EnrollmentParents(SourceRecordRef row)
    {
        var projected=Project(new SourceDeclaration("LegacyTms",EntityKind.Enrollment),row.Fields);
        if(projected.IdentityProblem is not null || projected.NaturalIdentity!=row.NaturalIdentity || projected.ExternalId!=row.ExternalId)
            return null;
        var learner=Normalize(Cell(row.Fields,"emp_no"));
        var code=Normalize(Cell(row.Fields,"course_code")); var revision=Normalize(Cell(row.Fields,"course_revision"));
        return learner is null || code is null || revision is null?null:(learner,Digest("coaequo-course-v1",code,revision));
    }
    private static string? Cell(IReadOnlyDictionary<string, SourceValue> cells, string field) =>
        cells.TryGetValue(field, out var cell) && cell.Kind == SourceValueKind.Value ? cell.Text : null;

    private static string? Normalize(string? raw)
    {
        var value = raw?.Trim();
        return ValidToken(value) ? value!.ToUpperInvariant() : null;
    }

    private static bool ValidToken(string? value) => value is { Length: >= 1 and <= 128 } &&
        char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    // The V2 simulator independently verifies the same length-prefixed identity contract at intake.
    private static string Digest(string domain, params string[] parts)
    {
        var input = new StringBuilder(domain).Append('\n');
        foreach (var part in parts)
            input.Append(part.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(part);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input.ToString())));
    }

    internal sealed record Projection(string? ExternalId, string? NaturalIdentity, string? IdentityProblem);
}
