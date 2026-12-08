namespace SnapFix.Api.Infrastructure.Storage;

/// <summary>Where photos are kept (ADR 0022).</summary>
public sealed class PhotoStoreOptions
{
    public const string SectionName = "Photos";

    /// <summary>An absolute folder. In production, a Docker volume that only the API and the backup tool mount.</summary>
    public string Root { get; set; } = string.Empty;

    public bool IsValid => Root.Length > 0 && Path.IsPathFullyQualified(Root);
}
