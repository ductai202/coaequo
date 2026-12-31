namespace Coaequo.Modules.Sources.Contracts;

public enum EntityKind { Learner, Course, Enrollment }

/// <summary>A validated, explicit declaration for an immutable synthetic CSV source.</summary>
internal readonly record struct SourceDeclaration(string System, EntityKind Kind)
{
    public string EntityName => Kind switch
    {
        EntityKind.Learner => "learner",
        EntityKind.Course => "course",
        EntityKind.Enrollment => "enrollment",
        _ => throw new InvalidOperationException("Unsupported entity kind.")
    };

    public string ExternalIdField => System switch
    {
        "LegacyTms" => "tms_id",
        "LegacyLms" => "lms_id",
        "TargetExport" => "target_id",
        _ => throw new InvalidOperationException("Unsupported source system.")
    };

    public static SourceDeclaration? Parse(string? system, string? entity) => (system, entity) switch
    {
        ("LegacyTms" or "LegacyLms" or "TargetExport", "learner") => new SourceDeclaration(system!, EntityKind.Learner),
        ("LegacyTms" or "LegacyLms" or "TargetExport", "course") => new SourceDeclaration(system!, EntityKind.Course),
        ("LegacyTms" or "LegacyLms" or "TargetExport", "enrollment") => new SourceDeclaration(system!, EntityKind.Enrollment),
        _ => null
    };
}
