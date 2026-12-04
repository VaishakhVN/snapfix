using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations;

internal sealed class ConversationLock(AppDbContext db, ITenantContext tenant) : IConversationLock
{
    public async Task<bool> TryLockAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("A conversation is locked until the end of a transaction.");
        }

        var tenantId = tenant.TenantId;
        var contactId = await db.Set<Conversation>()
            .Where(c => c.Id == conversationId)
            .Select(c => (Guid?)c.ContactId)
            .SingleOrDefaultAsync(cancellationToken);
        if (contactId is null)
        {
            return false;
        }

        await db.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM customer_contacts WHERE tenant_id = {tenantId} AND id = {contactId} FOR UPDATE", cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM conversations WHERE tenant_id = {tenantId} AND id = {conversationId} FOR UPDATE", cancellationToken);
        return true;
    }
}
