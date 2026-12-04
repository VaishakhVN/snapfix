namespace SnapFix.Api.Modules.Assistant.Model;

/// <summary>Answers from a script. For the simulator and tests only.</summary>
public sealed class FakeAssistantModel(Func<AssistantModelRequest, AssistantModelOutput> script) : IAssistantModel
{
    private int _calls;

    public int Calls => _calls;

    public Task<AssistantModelOutput> NextAsync(AssistantModelRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _calls);
        return Task.FromResult(script(request));
    }
}
