using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Storage;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations.Photos;

/// <summary>A link that anyone holding it can use until it expires.</summary>
public sealed record PhotoLinkResponse(string Url, DateTimeOffset ExpiresAt)
{
    /// <summary>Leaves out the link, so that logging a response cannot leak it.</summary>
    public override string ToString() => nameof(PhotoLinkResponse);
}

public static class PhotoEndpoints
{
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(5);

    public static void MapPhotoEndpoints(this RouteGroupBuilder api)
    {
        api.MapGroup("/conversations")
            .WithTags("Conversations")
            .RequireAuthorization()
            .RequireTenant()
            .MapGet("/{id:guid}/photos/{photoId:guid}/link", GetLink)
            .WithName("GetPhotoLink")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>Returns a link to one photo, valid for 5 minutes.</summary>
    internal static async Task<Results<Ok<PhotoLinkResponse>, ProblemHttpResult>> GetLink(
        Guid id,
        Guid photoId,
        AppDbContext db,
        ITenantContext tenant,
        BlobStore blobs,
        TimeProvider time,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        // The lookup is the only thing that ties a file to a shop: storage has no row-level security.
        var exists = await (
            from photo in db.Set<MessagePhoto>()
            join message in db.Set<Message>() on photo.MessageId equals message.Id
            where photo.Id == photoId && message.ConversationId == id
            select photo.Id).AnyAsync(cancellationToken);
        if (!exists)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Photo not found.");
        }

        response.Headers.CacheControl = "no-store";
        var expiresAt = time.GetUtcNow() + LinkLifetime;
        var link = blobs.CreateReadLink(MessagePhoto.BlobName(tenant.TenantId, photoId), expiresAt);
        return TypedResults.Ok(new PhotoLinkResponse(link.AbsoluteUri, expiresAt));
    }
}
