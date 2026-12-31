namespace Coaequo.Modules.Review.Contracts;

/// <summary>An immutable content/revision pin, not permission to approve or dispatch.</summary>
public sealed record PolicyRevisionRef(Guid RevisionId,long Revision,string Digest);
