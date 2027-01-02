using System.Text.RegularExpressions;
using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Inventory.Domain;

/// <summary>A spare part the shop stocks (ADR 0027, decision 1). A part is archived, never deleted, and its SKU never changes (D17).</summary>
public sealed class Part : ITenantOwned
{
    /// <summary>
    /// Letters and digits, and hyphens, up to 40 characters. The SKU is unique within a shop, ignoring case. The pattern ends with \z,
    /// because $ would also match before a final line feed, which the database refuses.
    /// </summary>
    public static readonly Regex SkuPattern = new(@"^[A-Za-z0-9][A-Za-z0-9-]{0,39}\z", RegexOptions.CultureInvariant);

    public const int MaxNameLength = 120;

    private Part(Guid id, Guid tenantId, string sku, string name, int? reorderLevel, DateTimeOffset createdAt)
    {
        Id = id;
        TenantId = tenantId;
        Sku = sku;
        Name = name;
        ReorderLevel = reorderLevel;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Sku { get; private set; }

    public string Name { get; private set; }

    /// <summary>The available quantity at or below which the part is on the low-stock list. Null: never low.</summary>
    public int? ReorderLevel { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset? ArchivedAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public bool IsArchived => ArchivedAt is not null;

    /// <summary>Creates a part. The input must already have passed <see cref="IsValidSku"/>, <see cref="IsValidName"/> and the level rule.</summary>
    public static Part Create(Guid tenantId, string sku, string name, int? reorderLevel, DateTimeOffset now) =>
        new(Guid.CreateVersion7(), tenantId, sku, name.Trim(), reorderLevel, now) { Version = 1 };

    public static bool IsValidSku(string? sku) => sku is not null && SkuPattern.IsMatch(sku);

    /// <summary>Some text within the length, without control characters, as a service's name.</summary>
    public static bool IsValidName(string? name) =>
        name?.Trim() is { Length: > 0 and <= MaxNameLength } text && !text.Any(char.IsControl);

    /// <summary>Changes the name and the reorder level. The SKU is not among them (D17).</summary>
    public void Update(string name, int? reorderLevel)
    {
        Name = name.Trim();
        ReorderLevel = reorderLevel;
        Version++;
    }

    public void Archive(DateTimeOffset now)
    {
        ArchivedAt = now;
        Version++;
    }

    /// <summary>Restores the normal rules for an archived part (ADR 0027, R8).</summary>
    public void Unarchive()
    {
        ArchivedAt = null;
        Version++;
    }
}
