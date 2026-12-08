using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Conversations.Domain;

/// <summary>A message's cleaned photo. Its file is named from the IDs (PhotoStore) and its path is never sent to a client.</summary>
public sealed class MessagePhoto : ITenantOwned
{
    private MessagePhoto()
    {
    }

    /// <summary>Random and new for every attempt to store a photo, so no two attempts share a file.</summary>
    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid MessageId { get; private set; }

    /// <summary>From 0, in the order sent.</summary>
    public int Position { get; private set; }

    public string ContentType { get; private set; } = string.Empty;

    public int Width { get; private set; }

    public int Height { get; private set; }
}
