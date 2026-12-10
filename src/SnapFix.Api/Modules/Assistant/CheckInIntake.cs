using SnapFix.Api.Modules.Assistant.Contracts;
using SnapFix.Api.Modules.Assistant.Domain;

namespace SnapFix.Api.Modules.Assistant;

/// <summary>The intake reads that check-in uses (ADR 0024). Revisions are append-only, so a past reading never changes.</summary>
internal sealed class CheckInIntake(IntakeLog log) : ICheckInIntake
{
    public async Task<IntakeAsOf> ReadLatestAsync(Guid conversationId, CancellationToken cancellationToken) =>
        Summarize(await log.ReadAsync(conversationId, cancellationToken), through: null);

    public async Task<IntakeAsOf> ReadAsOfAsync(Guid conversationId, long throughSequence, CancellationToken cancellationToken) =>
        Summarize(await log.ReadAsync(conversationId, cancellationToken), throughSequence);

    private static IntakeAsOf Summarize(IEnumerable<IntakeRevision> revisions, long? through)
    {
        var counted = revisions.Where(r => through is not { } limit || r.Sequence <= limit).ToList();
        var effective = EffectiveIntake.From(counted);
        return new IntakeAsOf(
            through ?? counted.Max(r => (long?)r.Sequence) ?? 0,
            effective.GetValueOrDefault(IntakeField.Device)?.Value,
            effective.GetValueOrDefault(IntakeField.Symptoms)?.Value);
    }
}
