using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Storage;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations.Photos;

public static class PhotoEndpoints
{
    /// <summary>The only types a stored photo can have: every photo is decoded and re-encoded before it is stored.</summary>
    private static readonly HashSet<string> StoredTypes = ["image/jpeg", "image/png", "image/webp"];

    public static void MapPhotoEndpoints(this RouteGroupBuilder api)
    {
        api.MapGroup("/conversations")
            .WithTags("Conversations")
            .RequireAuthorization()
            .RequireTenant()
            .MapGet("/{id:guid}/photos/{photoId:guid}", GetPhoto)
            .WithName("GetPhoto")
            .Produces(StatusCodes.Status200OK, contentType: "image/jpeg", additionalContentTypes: ["image/png", "image/webp"])
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>
    /// One photo of the conversation, served by the API itself over its HTTPS (ADR 0022). 404 for a photo of another
    /// conversation or shop, and for one whose file is not in this store (for example, one from before it).
    /// </summary>
    internal static async Task<Results<FileContentHttpResult, ProblemHttpResult>> GetPhoto(
        Guid id,
        Guid photoId,
        AppDbContext db,
        ITenantContext tenant,
        PhotoStore store,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        // The lookup is the only thing that ties a file to a shop: the store has no row-level security.
        var contentType = await (
            from photo in db.Set<MessagePhoto>()
            join message in db.Set<Message>() on photo.MessageId equals message.Id
            where photo.Id == photoId && message.ConversationId == id
            select photo.ContentType).SingleOrDefaultAsync(cancellationToken);
        if (contentType is null || !StoredTypes.Contains(contentType))
        {
            return NotFound();
        }

        var content = await store.DownloadAsync(tenant.TenantId, photoId, PhotoRules.MaxStoredBytes, cancellationToken);
        if (content is null)
        {
            return NotFound();
        }

        // Never cached: a sign-in that ends must not leave photos behind on a shared device.
        response.Headers.CacheControl = "private, no-store";
        response.Headers.ContentDisposition = "inline";
        return TypedResults.File(content, contentType);
    }

    private static ProblemHttpResult NotFound() =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Photo not available.");
}
