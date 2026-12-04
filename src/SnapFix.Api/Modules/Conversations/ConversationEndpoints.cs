using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Delivery;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations;

public static class ConversationEndpoints
{
    public const int ConversationsPerPage = 30;
    public const int MessagesPerPage = 50;
    private const int PreviewLength = 100;

    public static void MapConversationEndpoints(this RouteGroupBuilder api)
    {
        var conversations = api.MapGroup("/conversations")
            .WithTags("Conversations")
            .RequireAuthorization()
            .RequireTenant()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        conversations.MapGet("/", GetConversations).WithName("GetConversations");
        conversations.MapGet("/{id:guid}/messages", GetMessages)
            .WithName("GetMessages")
            .ProducesProblem(StatusCodes.Status404NotFound);
        conversations.MapPost("/{id:guid}/replies", CreateReply)
            .WithName("CreateReply")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        conversations.MapPost("/{id:guid}/resume", ResumeAssistant)
            .WithName("ResumeAssistant")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>Returns 30 conversations, newest activity first.</summary>
    internal static async Task<Results<Ok<ConversationPage>, ValidationProblem>> GetConversations(
        string? cursor, AppDbContext db, HttpResponse response, CancellationToken cancellationToken)
    {
        var conversations = db.Set<Conversation>().AsNoTracking();
        if (cursor is not null)
        {
            if (!PageCursor.TryDecode(cursor, out var time, out var id))
            {
                return TypedResults.ValidationProblem(PageCursor.Invalid);
            }

            conversations = conversations.Where(c =>
                EF.Functions.LessThan(ValueTuple.Create(c.LastActivityAt, c.Id), ValueTuple.Create(time, id)));
        }

        var rows = await (
            from conversation in conversations
            join contact in db.Set<CustomerContact>() on conversation.ContactId equals contact.Id
            orderby conversation.LastActivityAt descending, conversation.Id descending
            select new
            {
                conversation.Id,
                conversation.LastActivityAt,
                conversation.HandledBy,
                conversation.HandlingReason,
                conversation.NeedsAttention,
                conversation.HazardReportedAt,
                conversation.HazardNeedsAttention,
                contact.Address,
                Consent = db.Set<ConsentEvent>().Where(e => e.ContactId == contact.Id)
                    .OrderByDescending(e => e.Sequence).Select(e => (ConsentChange?)e.Change).FirstOrDefault(),
                Latest = db.Set<Message>().Where(m => m.ConversationId == conversation.Id)
                    .OrderByDescending(m => m.Sequence)
                    .Select(m => new
                    {
                        m.Direction,
                        Text = m.Text == null ? null : m.Text.Substring(0, PreviewLength),
                        m.Status,
                        Photos = db.Set<MessagePhoto>().Count(p => p.MessageId == m.Id),
                    })
                    .FirstOrDefault(),
            })
            .Take(ConversationsPerPage + 1)
            .ToListAsync(cancellationToken);

        var page = rows.Take(ConversationsPerPage).Select(r => new ConversationSummary(
            r.Id,
            r.Address,
            r.Consent == ConsentChange.OptedOut,
            r.LastActivityAt,
            r.Latest is null
                ? null
                : new MessagePreview(r.Latest.Direction.ToString(), r.Latest.Text, r.Latest.Photos, r.Latest.Status?.ToString()),
            new ConversationHandling(
                r.HandledBy.ToString(), r.HandlingReason?.ToString(), r.NeedsAttention, r.HazardReportedAt, r.HazardNeedsAttention)))
            .ToList();
        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new ConversationPage(
            page, rows.Count > page.Count ? PageCursor.Encode(page[^1].LastActivityAt, page[^1].Id) : null));
    }

    /// <summary>Returns 50 messages of one conversation, newest first.</summary>
    internal static async Task<Results<Ok<MessagePage>, ValidationProblem, ProblemHttpResult>> GetMessages(
        Guid id,
        string? cursor,
        AppDbContext db,
        ContactConsent consent,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var before = long.MaxValue;
        if (cursor is not null && !PageCursor.TryDecode(cursor, out before))
        {
            return TypedResults.ValidationProblem(PageCursor.Invalid);
        }

        var contact = await (
            from conversation in db.Set<Conversation>()
            join c in db.Set<CustomerContact>() on conversation.ContactId equals c.Id
            where conversation.Id == id
            select new
            {
                c.Id,
                c.Address,
                conversation.HandledBy,
                conversation.HandlingReason,
                conversation.NeedsAttention,
                conversation.HazardReportedAt,
                conversation.HazardNeedsAttention,
            }).SingleOrDefaultAsync(cancellationToken);
        if (contact is null)
        {
            return NotFound();
        }

        var messages = await db.Set<Message>().AsNoTracking()
            .Where(m => m.ConversationId == id && m.Sequence < before)
            .OrderByDescending(m => m.Sequence)
            .Take(MessagesPerPage + 1)
            .ToListAsync(cancellationToken);
        var page = messages.Take(MessagesPerPage).ToList();
        var ids = page.Select(m => m.Id).ToList();
        var photos = (await db.Set<MessagePhoto>().AsNoTracking()
            .Where(p => ids.Contains(p.MessageId))
            .OrderBy(p => p.Position)
            .ToListAsync(cancellationToken)).ToLookup(p => p.MessageId);

        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new MessagePage(
            contact.Address,
            await consent.IsOptedOutAsync(contact.Id, cancellationToken),
            new ConversationHandling(
                contact.HandledBy.ToString(), contact.HandlingReason?.ToString(), contact.NeedsAttention,
                contact.HazardReportedAt, contact.HazardNeedsAttention),
            [.. page.Select(m => new MessageResponse(
                m.Id, m.Direction.ToString(), m.Text, m.ReceivedAt, m.Status?.ToString(), m.ClientMessageId, m.Origin?.ToString(),
                [.. photos[m.Id].Select(p => new PhotoResponse(p.Id, p.Width, p.Height))]))],
            messages.Count > page.Count ? PageCursor.Encode(page[^1].Sequence) : null));
    }

    /// <summary>Queues a reply. Sending the same one again returns the original.</summary>
    internal static async Task<Results<Created<ReplyResponse>, Ok<ReplyResponse>, ValidationProblem, ProblemHttpResult>> CreateReply(
        Guid id,
        ReplyRequest request,
        SaveReply replies,
        IEnumerable<IOutboundChannel> channels,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        // The strictest channel's limit, so that a reply fits whichever channel its conversation uses (ADR 0013).
        var maxLength = channels.Min(c => c.Capabilities.MaxTextLength);
        var errors = ReplyRules.Validate(request.ClientMessageId, request.Text, maxLength);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var senderId = Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var (outcome, messageId) = await replies.HandleAsync(
            id, request.ClientMessageId, request.Text!, senderId, cancellationToken);
        return outcome switch
        {
            SaveReplyOutcome.Saved => TypedResults.Created((string?)null, new ReplyResponse(messageId!.Value)),
            SaveReplyOutcome.Repeated => TypedResults.Ok(new ReplyResponse(messageId!.Value)),
            SaveReplyOutcome.UnknownConversation => NotFound(),
            SaveReplyOutcome.IdReused => TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "This reply's ID was used for a different reply.",
                type: ProblemTypes.ReplyIdReused),
            SaveReplyOutcome.OptedOut => TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "The customer has opted out of messages.",
                type: ProblemTypes.ContactOptedOut),
            _ => throw new InvalidOperationException($"Unexpected outcome {outcome}."),
        };
    }

    /// <summary>Lets the assistant handle the conversation again and acknowledges what needs attention. Repeating it begins no new period.</summary>
    internal static async Task<Results<NoContent, ProblemHttpResult>> ResumeAssistant(
        Guid id, IConversationLock conversations, AppDbContext db, CancellationToken cancellationToken)
    {
        if (!await conversations.TryLockAsync(id, cancellationToken))
        {
            return NotFound();
        }

        await db.Set<Conversation>().Where(c => c.Id == id && c.HandledBy == ConversationHandler.Staff).ExecuteUpdateAsync(
            s => s.SetProperty(c => c.HandledBy, ConversationHandler.Assistant)
                .SetProperty(c => c.HandlingPeriod, c => c.HandlingPeriod + 1)
                .SetProperty(c => c.HandlingReason, (HandlingReason?)null),
            cancellationToken);
        await db.Set<Conversation>().Where(c => c.Id == id)
            .ExecuteUpdateAsync(
                s => s.SetProperty(c => c.NeedsAttention, false).SetProperty(c => c.HazardNeedsAttention, false), cancellationToken);
        return TypedResults.NoContent();
    }

    private static ProblemHttpResult NotFound() =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Conversation not found.");
}
