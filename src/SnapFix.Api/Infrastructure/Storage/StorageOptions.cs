namespace SnapFix.Api.Infrastructure.Storage;

/// <summary>Where files are stored. Never log an instance: it holds a credential.</summary>
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>How the API reaches the account. Azurite's ends with the account name.</summary>
    public string ServiceEndpoint { get; set; } = string.Empty;

    /// <summary>How a browser reaches the same account.</summary>
    public string PublicEndpoint { get; set; } = string.Empty;

    public string AccountName { get; set; } = string.Empty;

    /// <summary>Locally, Azurite's published key. Managed identity replaces it in Milestone 7.</summary>
    public string AccountKey { get; set; } = string.Empty;

    public string Container { get; set; } = "photos";

    /// <summary>Local development only: allows links over plain http.</summary>
    public bool AllowHttpLinks { get; set; }

    public bool IsValid =>
        IsHttp(ServiceEndpoint)
        && IsHttp(PublicEndpoint)
        && (AllowHttpLinks || PublicEndpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        && AccountName.Length > 0
        && Container.Length > 0
        && AccountKey.Length > 0
        && Convert.TryFromBase64String(AccountKey, new byte[AccountKey.Length], out _);

    /// <summary>For the Content Security Policy.</summary>
    public string PublicOrigin => new Uri(PublicEndpoint).GetLeftPart(UriPartial.Authority);

    private static bool IsHttp(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && uri.Query.Length == 0
        && uri.Fragment.Length == 0
        && uri.UserInfo.Length == 0;
}
