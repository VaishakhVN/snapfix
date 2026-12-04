using SnapFix.Api.Modules.Assistant.Domain;

namespace SnapFix.Api.Modules.Assistant.Model;

/// <summary>
/// The fake's deterministic accounting (ADR 0009): one token per character of the complete request, which is therefore also
/// an exact bound, and one per character of the answer's rendering. Its price is zero unless a test sets one.
/// </summary>
public sealed class FakeAccounting(long inputMicrosPerMillion = 0, long outputMicrosPerMillion = 0)
{
    /// <summary>The most a fake answer may use. A rendering beyond it is still charged in full.</summary>
    public const int MaxOutputTokens = 1_000;

    public static ModelIdentity Identity { get; } = new("Fake", "demo-script", $"fake-{TurnProtocol.Version}");

    public long InputMicrosPerMillion { get; set; } = inputMicrosPerMillion;

    public long OutputMicrosPerMillion { get; set; } = outputMicrosPerMillion;

    public ModelBound Bound(AssistantModelRequest request) =>
        new(ModelSession.Measure(request), MaxOutputTokens, InputMicrosPerMillion, OutputMicrosPerMillion, IsDefensible: true);

    public static ModelUsageReport Usage(AssistantModelRequest request, AssistantModelOutput output) =>
        new(ModelSession.Measure(request), Render(output), UsageSource.Estimated);

    private static long Render(AssistantModelOutput output) => output switch
    {
        AssistantModelOutput.Reply { Value: var reply } =>
            reply.Template.Length + reply.References.Sum(r => r.Kind.ToString().Length + r.Id.Length),
        AssistantModelOutput.CallTools { Calls: var calls } =>
            calls.Sum(c => c.Id.Length + c.Name.Length + c.Arguments.Sum(a => a.Key.Length + a.Value.Length)),
        _ => 1,
    };
}

/// <summary>Answers from a script. For the simulator and tests only.</summary>
public sealed class FakeAssistantModel(Func<AssistantModelRequest, AssistantModelOutput> script) : IAssistantModel
{
    private readonly FakeAccounting _accounting = new();
    private int _calls;

    public int Calls => _calls;

    public ModelIdentity Identity => FakeAccounting.Identity;

    public ModelBound Bound(AssistantModelRequest request) => _accounting.Bound(request);

    public Task<ModelAnswer> NextAsync(AssistantModelRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _calls);
        var output = script(request);
        return Task.FromResult(new ModelAnswer(output, FakeAccounting.Usage(request, output)));
    }
}
