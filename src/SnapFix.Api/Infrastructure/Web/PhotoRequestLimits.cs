using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Mvc;

namespace SnapFix.Api.Infrastructure.Web;

/// <summary>
/// Limits for requests that carry photos (ADR 0005, section 7). Waiting requests have read no body, decoded nothing
/// and opened no transaction: this runs as middleware, before the endpoint binds anything.
/// </summary>
public static class PhotoRequestLimits
{
    public const string Policy = "photo-requests";
    public const int MaxActive = 1;
    public const int MaxWaiting = 10;

    /// <summary>Three photos of 10 MB, the text and the multipart framing.</summary>
    public const int MaxBodyBytes = 32 * 1024 * 1024;

    /// <summary>
    /// From admission. A slow upload cannot hold a slot for longer, and no request outlives the hour after which an
    /// unreferenced photo is deleted.
    /// </summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    /// <summary>Every endpoint that accepts photos must call this.</summary>
    public static TBuilder LimitPhotoRequests<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireRateLimiting(Policy);
        builder.WithRequestTimeout(Policy);
        return builder.WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes));
    }

    public static IServiceCollection AddPhotoRequestLimits(this IServiceCollection services)
    {
        services.AddRateLimiter(options => options.AddPolicy(
            Policy,
            // One partition: the limit is for the whole process.
            _ => RateLimitPartition.GetConcurrencyLimiter(Policy, _ => new ConcurrencyLimiterOptions
            {
                PermitLimit = MaxActive,
                QueueLimit = MaxWaiting,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            })));
        services.AddRequestTimeouts(options => options.AddPolicy(
            Policy,
            new RequestTimeoutPolicy { Timeout = Timeout, TimeoutStatusCode = StatusCodes.Status408RequestTimeout }));
        return services;
    }

    /// <summary>
    /// After authorization, so that anonymous requests take no slot, and the timeout inside the limit, so that it
    /// starts at admission.
    /// </summary>
    public static IApplicationBuilder UseRequestLimits(this IApplicationBuilder app) =>
        app.UseRateLimiter().UseRequestTimeouts();
}
