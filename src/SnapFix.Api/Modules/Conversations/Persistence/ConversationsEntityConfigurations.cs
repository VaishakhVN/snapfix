using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations.Persistence;

// References include tenant_id, because referential checks bypass row-level security. The keys to tenants are
// mapped in Infrastructure.Persistence, which may know the Shops module.

/// <summary>Until a channel authenticates its provider, the database refuses it too.</summary>
internal static class SupportedChannels
{
    public const string Check = "channel = 'Simulated'";
}

internal sealed class ChannelEndpointConfiguration : IEntityTypeConfiguration<ChannelEndpoint>
{
    public void Configure(EntityTypeBuilder<ChannelEndpoint> builder)
    {
        builder.ToTable("channel_endpoints", table =>
            table.HasCheckConstraint("ck_channel_endpoints_channel", SupportedChannels.Check));
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Channel).HasConversion<string>().HasMaxLength(20);
        builder.Property(e => e.Address).HasMaxLength(InboundMessageRules.EndpointAddressMaxLength);
        builder.HasIndex(e => new { e.Channel, e.Address }).IsUnique();
    }
}

internal sealed class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> builder)
    {
        builder.ToTable("customers");
        builder.HasKey(c => new { c.TenantId, c.Id });
        builder.Property(c => c.Id).ValueGeneratedNever();
    }
}

internal sealed class CustomerContactConfiguration : IEntityTypeConfiguration<CustomerContact>
{
    public void Configure(EntityTypeBuilder<CustomerContact> builder)
    {
        builder.ToTable("customer_contacts", table =>
        {
            table.HasCheckConstraint("ck_customer_contacts_channel", SupportedChannels.Check);
            table.HasCheckConstraint(
                "ck_customer_contacts_address", $"address ~ '{InboundMessageRules.ContactAddressPattern}'");
        });
        builder.HasKey(c => new { c.TenantId, c.Id });
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Channel).HasConversion<string>().HasMaxLength(20);
        builder.Property(c => c.Address).HasMaxLength(16);
        builder.HasIndex(c => new { c.TenantId, c.Channel, c.Address }).IsUnique();
        builder.HasOne<Customer>().WithMany()
            .HasForeignKey(c => new { c.TenantId, c.CustomerId }).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ConversationConfiguration : IEntityTypeConfiguration<Conversation>
{
    public void Configure(EntityTypeBuilder<Conversation> builder)
    {
        builder.ToTable("conversations");
        builder.HasKey(c => new { c.TenantId, c.Id });
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.HasIndex(c => new { c.TenantId, c.ContactId }).IsUnique();
        builder.HasOne<CustomerContact>().WithMany()
            .HasForeignKey(c => new { c.TenantId, c.ContactId }).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MessageConfiguration : IEntityTypeConfiguration<Message>
{
    public void Configure(EntityTypeBuilder<Message> builder)
    {
        builder.ToTable("messages", table =>
        {
            table.HasCheckConstraint("ck_messages_channel", SupportedChannels.Check);
            table.HasCheckConstraint("ck_messages_text", "text <> ''");
        });
        builder.HasKey(m => new { m.TenantId, m.Id });
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.Sequence).UseIdentityAlwaysColumn();
        builder.Property(m => m.Channel).HasConversion<string>().HasMaxLength(20);
        builder.Property(m => m.ProviderMessageId).HasMaxLength(InboundMessageRules.ProviderMessageIdMaxLength);
        builder.Property(m => m.Text).HasMaxLength(InboundMessageRules.TextMaxLength);
        builder.HasIndex(m => new { m.TenantId, m.Channel, m.ProviderMessageId }).IsUnique();
        builder.HasIndex(m => new { m.TenantId, m.ConversationId, m.Sequence }).IsUnique();
        builder.HasOne<Conversation>().WithMany()
            .HasForeignKey(m => new { m.TenantId, m.ConversationId }).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>The migration adds the append-only trigger, which EF Core cannot model.</summary>
internal sealed class ConsentEventConfiguration : IEntityTypeConfiguration<ConsentEvent>
{
    public void Configure(EntityTypeBuilder<ConsentEvent> builder)
    {
        builder.ToTable("consent_events", table =>
            table.HasCheckConstraint("ck_consent_events_change", "change IN ('OptedOut', 'OptedIn')"));
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Sequence).UseIdentityAlwaysColumn();
        builder.Property(e => e.Change).HasConversion<string>().HasMaxLength(20);
        builder.Property(e => e.Locale).HasMaxLength(35);
        builder.HasIndex(e => new { e.TenantId, e.ContactId, e.Sequence }).IsUnique();
        builder.HasIndex(e => new { e.TenantId, e.MessageId }).IsUnique();
        builder.HasOne<CustomerContact>().WithMany()
            .HasForeignKey(e => new { e.TenantId, e.ContactId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Message>().WithMany()
            .HasForeignKey(e => new { e.TenantId, e.MessageId }).OnDelete(DeleteBehavior.Restrict);
    }
}
