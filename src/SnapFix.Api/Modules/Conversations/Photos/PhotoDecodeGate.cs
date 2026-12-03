namespace SnapFix.Api.Modules.Conversations.Photos;

/// <summary>
/// At most one photo is decoded at a time in this process, whatever the number of requests. Two needed more memory than
/// agreed (ADR 0005, section 7).
/// </summary>
public sealed class PhotoDecodeGate : IDisposable
{
    public const int MaxActive = 1;

    private readonly SemaphoreSlim _slots = new(MaxActive, MaxActive);

    /// <summary>Dispose the result when the re-encoded photo is complete and the decoded one released.</summary>
    public async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
    {
        await _slots.WaitAsync(cancellationToken);
        return new Slot(_slots);
    }

    public void Dispose() => _slots.Dispose();

    private sealed class Slot(SemaphoreSlim slots) : IDisposable
    {
        private SemaphoreSlim? _slots = slots;

        public void Dispose() => Interlocked.Exchange(ref _slots, null)?.Release();
    }
}
