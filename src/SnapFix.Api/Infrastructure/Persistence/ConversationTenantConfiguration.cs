using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.Api.Modules.Shops.Domain;

namespace SnapFix.Api.Infrastructure.Persistence;

/// <summary>
/// The Conversations module's keys to tenants. They live here because a module may not know another's entities.
/// The other tables reach a tenant through these.
/// </summary>
internal sealed class ConversationTenantConfiguration
    : IEntityTypeConfiguration<ChannelEndpoint>, IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<ChannelEndpoint> builder) =>
        builder.HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Restrict);

    public void Configure(EntityTypeBuilder<Customer> builder) =>
        builder.HasOne<Tenant>().WithMany().HasForeignKey(c => c.TenantId).OnDelete(DeleteBehavior.Restrict);
}
