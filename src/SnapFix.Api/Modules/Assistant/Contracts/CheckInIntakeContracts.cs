namespace SnapFix.Api.Modules.Assistant.Contracts;

/// <summary>The intake as it counted through a revision (ADR 0024).</summary>
/// <param name="Sequence">The revision it was read through: the latest when none was named, 0 when nothing is recorded.</param>
/// <param name="Device">The device as it counts, or null.</param>
/// <param name="Symptoms">The symptoms as they count, or null.</param>
public sealed record IntakeAsOf(long Sequence, string? Device, string? Symptoms);

/// <summary>What a check-in reviews and links from a conversation's intake.</summary>
public interface ICheckInIntake
{
    /// <summary>
    /// The intake as it counts now. Call under the conversation lock, so that no revision can be added until the caller's
    /// transaction ends.
    /// </summary>
    Task<IntakeAsOf> ReadLatestAsync(Guid conversationId, CancellationToken cancellationToken);

    /// <summary>
    /// The intake as it counted through a revision: revisions after it do not count, and staff corrections before it win.
    /// </summary>
    Task<IntakeAsOf> ReadAsOfAsync(Guid conversationId, long throughSequence, CancellationToken cancellationToken);
}
