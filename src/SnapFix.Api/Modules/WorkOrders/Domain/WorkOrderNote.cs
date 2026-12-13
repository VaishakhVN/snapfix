using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.WorkOrders.Domain;

/// <summary>The kind of a note. It decides which phase may take it (ADR 0025, decision 4).</summary>
public enum NoteKind
{
    Diagnosis,
    Repair,
    General,
}

/// <summary>
/// A note on a work order. Append-only, and personal data: it can name customers, devices and people, so it never appears
/// in a log, an event, a URL or a problem detail (ADR 0025).
/// </summary>
public sealed class WorkOrderNote : ITenantOwned
{
    public const int MaxBodyLength = 2000;

    private WorkOrderNote()
    {
    }

    public WorkOrderNote(
        Guid id, Guid tenantId, Guid workOrderId, long version, NoteKind kind, string body, Guid authorUserId,
        DateTimeOffset createdAt)
    {
        if (authorUserId == Guid.Empty)
        {
            throw new ArgumentException("Only a person writes a note.", nameof(authorUserId));
        }

        // The message names the limit only, never the text.
        var trimmed = (body ?? string.Empty).Trim();
        if (trimmed.Length is 0 or > MaxBodyLength)
        {
            throw new ArgumentException($"A note is 1 to {MaxBodyLength} characters.", nameof(body));
        }

        Id = id;
        TenantId = tenantId;
        WorkOrderId = workOrderId;
        Version = version;
        Kind = kind;
        Body = trimmed;
        AuthorUserId = authorUserId;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid WorkOrderId { get; private set; }

    /// <summary>The work order's version after this note was added. Phases compare against it.</summary>
    public long Version { get; private set; }

    public NoteKind Kind { get; private set; }

    public string Body { get; private set; } = string.Empty;

    public Guid AuthorUserId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
}
