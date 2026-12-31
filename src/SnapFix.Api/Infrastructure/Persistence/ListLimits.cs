using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace SnapFix.Api.Infrastructure.Persistence;

/// <summary>
/// The most a shop may have of each list that grows by hand (ADR 0021). A count is checked under a lock of its own, so that
/// two additions at once cannot both pass it.
/// </summary>
public static class ListLimits
{
    public const int ActiveServices = 200;

    /// <summary>Active (not archived) parts in one shop.</summary>
    public const int ActiveParts = 2000;

    /// <summary>Closures that end today or later, in UTC: a day early, so never fewer than the shop's own upcoming ones.</summary>
    public const int UpcomingClosures = 500;

    /// <summary>How far back the closure list reaches.</summary>
    public const int PastClosureDays = 90;

    public const int StaffAndDevices = 50;

    /// <summary>
    /// Serializes additions to one list of one shop until the transaction ends. An advisory lock of its own, not a row's,
    /// so that no existing lock order changes.
    /// </summary>
    public static Task LockAsync(AppDbContext db, Guid tenantId, string list, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("A list limit is checked inside the transaction that adds to the list.");
        }

        var key = $"{tenantId}:{list}";
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
    }

    public static ProblemHttpResult Reached(string what, int limit) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: $"This shop already has the most {what} SnapFix allows ({limit}).");
}
