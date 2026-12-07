using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations.Simulator;

/// <summary>Plays the customer of the signed-in shop. Mapped only when the simulator is on.</summary>
public static class SimulatorEndpoints
{
    private const int MaxContacts = 100;
    private const int MaxDeliveries = 50;

    public static void MapSimulatorEndpoints(this RouteGroupBuilder api)
    {
        var simulator = api.MapGroup("/simulator")
            .WithTags("Simulator")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        simulator.MapGet("/endpoints", GetEndpoints).RequireTenant().WithName("GetSimulatorEndpoints");
        simulator.MapGet("/contacts", GetContacts).RequireTenant().WithName("GetSimulatorContacts");
        simulator.MapGet("/contacts/{id:guid}/deliveries", GetDeliveries)
            .RequireTenant()
            .WithName("GetSimulatorDeliveries")
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Ingestion opens its own transaction, because losing to a simultaneous duplicate must undo everything.
        simulator.MapPost("/messages", SendMessage)
            .RequireTenantWithOwnTransaction()
            .LimitPhotoRequests()
            .WithName("SendSimulatorMessage")
            .ClassifyWrite(WriteKind.Other)
            .Accepts<SimulatorMessageForm>("multipart/form-data")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status408RequestTimeout)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>Returns the shop's simulated endpoints.</summary>
    internal static async Task<Ok<List<SimulatorEndpointResponse>>> GetEndpoints(
        ChannelEndpointDirectory endpoints, ITenantContext tenant, CancellationToken cancellationToken) =>
        TypedResults.Ok((await endpoints.ListAsync(tenant.TenantId, ChannelType.Simulated, cancellationToken))
            .Select(a => new SimulatorEndpointResponse(a)).ToList());

    /// <summary>Returns the 100 simulated contacts with the newest activity.</summary>
    internal static async Task<Ok<List<SimulatorContactResponse>>> GetContacts(
        AppDbContext db, CancellationToken cancellationToken) =>
        TypedResults.Ok(await (
            from conversation in db.Set<Conversation>().AsNoTracking()
            join contact in db.Set<CustomerContact>() on conversation.ContactId equals contact.Id
            where contact.Channel == ChannelType.Simulated
            orderby conversation.LastActivityAt descending, conversation.Id descending
            select new SimulatorContactResponse(contact.Id, contact.Address))
            .Take(MaxContacts).ToListAsync(cancellationToken));

    /// <summary>Returns the 50 newest replies that one contact received.</summary>
    internal static async Task<Results<Ok<List<SimulatorDeliveryResponse>>, ProblemHttpResult>> GetDeliveries(
        Guid id, AppDbContext db, HttpResponse response, CancellationToken cancellationToken)
    {
        if (!await db.Set<CustomerContact>().AnyAsync(c => c.Id == id && c.Channel == ChannelType.Simulated, cancellationToken))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Contact not found.");
        }

        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(await (
            from delivery in db.Set<SimulatedDelivery>().AsNoTracking()
            join message in db.Set<Message>() on delivery.MessageId equals message.Id
            join conversation in db.Set<Conversation>() on message.ConversationId equals conversation.Id
            where conversation.ContactId == id
            orderby message.Sequence descending
            select new SimulatorDeliveryResponse(message.Id, message.Text!, delivery.DeliveredAt))
            .Take(MaxDeliveries).ToListAsync(cancellationToken));
    }

    /// <summary>Sends a message as a customer.</summary>
    /// <remarks>
    /// The body is read only here, after the antiforgery check and within the limits, so the parameters must not bind
    /// anything from it.
    /// </remarks>
    internal static async Task<Results<Created<SimulatorMessageResponse>, Ok<SimulatorMessageResponse>, ValidationProblem, ProblemHttpResult>> SendMessage(
        HttpRequest request, IngestInboundMessage ingest, TimeProvider time, CancellationToken cancellationToken)
    {
        SimulatorMessage form;
        try
        {
            form = await SimulatorMessageReader.ReadAsync(request, cancellationToken);
        }
        catch (BadHttpRequestException exception)
        {
            // Such as a body over the limit (413).
            CloseConnection(request);
            return TypedResults.Problem(statusCode: exception.StatusCode, title: "The request could not be read.");
        }

        if (form.Errors.Count > 0)
        {
            if (HasUnreadBody(request))
            {
                CloseConnection(request);
            }

            return TypedResults.ValidationProblem(form.Errors);
        }

        var message = new InboundMessage(
            ChannelType.Simulated,
            form.Field(SimulatorMessageReader.ProviderMessageId),
            form.Field(SimulatorMessageReader.From),
            form.Field(SimulatorMessageReader.To),
            form.Field(SimulatorMessageReader.Text),
            time.GetUtcNow(),
            form.Photos);
        var result = await ingest.HandleAsync(message, cancellationToken);
        return result.Outcome switch
        {
            IngestOutcome.Stored => TypedResults.Created((string?)null, new SimulatorMessageResponse(result.MessageId, false)),
            IngestOutcome.Duplicate => TypedResults.Ok(new SimulatorMessageResponse(result.MessageId, true)),
            IngestOutcome.Invalid => TypedResults.ValidationProblem(new Dictionary<string, string[]>(result.Errors!)),
            IngestOutcome.UnknownEndpoint => TypedResults.Problem(
                statusCode: StatusCodes.Status404NotFound, title: "Endpoint not found."),
            IngestOutcome.ShopInactive => TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict, title: "This shop is inactive. Nothing was stored."),
            IngestOutcome.StorageUnavailable => TypedResults.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable, title: "The photos could not be stored. Try again."),
            _ => throw new InvalidOperationException($"Unexpected outcome {result.Outcome}."),
        };
    }

    /// <summary>
    /// The server may close the connection rather than receive the rest of a refused body. Without this header, a client
    /// would send its next request on it and lose that one. Later protocols end one stream instead, and forbid the header.
    /// </summary>
    private static void CloseConnection(HttpRequest request)
    {
        if (HttpProtocol.IsHttp11(request.Protocol))
        {
            request.HttpContext.Response.Headers.Connection = "close";
        }
    }

    /// <summary>Takes nothing from the network. Not known to be complete counts as unread.</summary>
    private static bool HasUnreadBody(HttpRequest request)
    {
        try
        {
            if (!request.BodyReader.TryRead(out var rest))
            {
                return true;
            }

            var isUnread = !rest.IsCompleted || !rest.Buffer.IsEmpty;
            request.BodyReader.AdvanceTo(rest.Buffer.Start);
            return isUnread;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            // The connection has failed already.
            return true;
        }
    }
}
