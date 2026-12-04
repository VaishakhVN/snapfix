using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Scheduling.Domain;

/// <summary>A time offered in one conversation for one service, with the terms offered. It holds no bench.</summary>
public sealed class OfferedSlot : ITenantOwned
{
    private OfferedSlot()
    {
    }

    public OfferedSlot(
        Guid id, Guid tenantId, Guid conversationId, Guid serviceId, BookingTime time, ServiceTerms terms, DateTimeOffset offeredAt)
    {
        Id = id;
        TenantId = tenantId;
        ConversationId = conversationId;
        ServiceId = serviceId;
        Time = time;
        Terms = terms;
        OfferedAt = offeredAt;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ConversationId { get; private set; }

    public Guid ServiceId { get; private set; }

    public BookingTime Time { get; private set; } = null!;

    public ServiceTerms Terms { get; private set; } = null!;

    public DateTimeOffset OfferedAt { get; private set; }
}
