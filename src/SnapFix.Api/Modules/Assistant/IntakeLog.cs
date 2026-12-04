using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Conversations.Contracts;

namespace SnapFix.Api.Modules.Assistant;

/// <summary>
/// Records intake values in the caller's transaction. The conversation's lock puts them in order. False if this shop has no
/// such conversation.
/// </summary>
internal sealed class IntakeLog(AppDbContext db, ITenantContext tenant, IConversationLock conversations, TimeProvider time)
{
    public Task<bool> RecordAsync(Guid conversationId, IntakeField field, string value, CancellationToken cancellationToken) =>
        AddAsync(conversationId, at => IntakeRevision.ByAssistant(tenant.TenantId, conversationId, field, value, at), cancellationToken);

    /// <summary>What the customer typed at the counter (ADR 0013).</summary>
    public Task<bool> RecordFromCustomerAsync(
        Guid conversationId, IntakeField field, string value, CancellationToken cancellationToken) =>
        AddAsync(conversationId, at => IntakeRevision.ByCustomer(tenant.TenantId, conversationId, field, value, at), cancellationToken);

    /// <param name="conversationId">The customer's conversation.</param>
    /// <param name="field">What is corrected.</param>
    /// <param name="value">Null to clear it.</param>
    /// <param name="staffUserId">Who corrects it.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <remarks>The same correction again is not recorded twice.</remarks>
    public async Task<bool> CorrectAsync(
        Guid conversationId, IntakeField field, string? value, Guid staffUserId, CancellationToken cancellationToken)
    {
        if (!await conversations.TryLockAsync(conversationId, cancellationToken))
        {
            return false;
        }

        var latest = await db.Set<IntakeRevision>().AsNoTracking()
            .Where(r => r.ConversationId == conversationId && r.Field == field && r.Author == IntakeAuthor.Staff)
            .OrderByDescending(r => r.Sequence)
            .FirstOrDefaultAsync(cancellationToken);
        return (latest is not null && latest.Value == value) || await AddAsync(
            conversationId,
            at => IntakeRevision.ByStaff(tenant.TenantId, conversationId, field, value, staffUserId, at),
            cancellationToken);
    }

    /// <summary>Every revision, oldest first.</summary>
    public Task<List<IntakeRevision>> ReadAsync(Guid conversationId, CancellationToken cancellationToken) =>
        db.Set<IntakeRevision>().AsNoTracking()
            .Where(r => r.ConversationId == conversationId)
            .OrderBy(r => r.Sequence)
            .ToListAsync(cancellationToken);

    private async Task<bool> AddAsync(
        Guid conversationId, Func<DateTimeOffset, IntakeRevision> create, CancellationToken cancellationToken)
    {
        if (!await conversations.TryLockAsync(conversationId, cancellationToken))
        {
            return false;
        }

        db.Add(create(time.GetUtcNow()));
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
