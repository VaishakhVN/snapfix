using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Storage;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations.Photos;

/// <summary>
/// Deletes a stored photo that no message refers to, because storage and PostgreSQL cannot commit together.
/// </summary>
/// <remarks>
/// Once this job has been claimed, no message can come to refer to its photo any more: saving one first locks the
/// job and requires that it has never been due (<see cref="JobEnqueuer.TryHoldBackAsync"/>).
/// </remarks>
internal sealed class DeleteUnreferencedPhoto(AppDbContext db, TenantUnitOfWork unitOfWork, BlobStore blobs) : IJobHandler
{
    public const string Kind = "delete-unreferenced-photo";

    public static readonly TimeSpan Delay = TimeSpan.FromHours(1);

    public async Task<JobCompletion> HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        bool isReferenced;
        await using (await unitOfWork.BeginReadOnlyAsync(cancellationToken))
        {
            isReferenced = await db.Set<MessagePhoto>().AnyAsync(p => p.Id == job.SubjectId, cancellationToken);
        }

        if (!isReferenced)
        {
            await blobs.DeleteAsync(MessagePhoto.BlobName(job.TenantId, job.SubjectId), cancellationToken);
        }

        return _ => Task.CompletedTask;
    }

    /// <summary>Nothing to record: the runner logs it, and the file stays until it is removed by hand.</summary>
    public Task<JobCompletion> DeadLetterAsync(JobContext job, CancellationToken cancellationToken) =>
        Task.FromResult<JobCompletion>(_ => Task.CompletedTask);
}
