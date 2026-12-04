using System.Text.Json;
using SnapFix.Api.Modules.Assistant;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Assistant.Model;

namespace SnapFix.IntegrationTests.Evals;

/// <summary>One call of the model: what it received and what it answered (null for a replayed provider error).</summary>
internal sealed record ModelExchange(AssistantModelRequest Request, AssistantModelOutput? Output);

/// <summary>
/// Answers from a fixture's replay, offline (ADR 0012). It stands in for a model so that the harness and the application can
/// be checked; it says nothing about how a real model behaves. Its token counts are the fake's own estimate.
/// </summary>
internal sealed class ReplayModel(bool acceptsImages, Guid service) : IAssistantModel
{
    public static readonly ModelIdentity ReplayIdentity = new("Replay", "offline-replay", $"replay-{TurnProtocol.Version}");

    private readonly FakeAccounting _accounting = new();
    private readonly Queue<EvalStep> _steps = new();
    private readonly List<ModelExchange> _exchanges = [];
    private readonly List<string> _errors = [];
    private int _ids;

    /// <summary>An ID that nothing in the shop has.</summary>
    public Guid Invented { get; } = Guid.NewGuid();

    public IReadOnlyList<ModelExchange> Exchanges
    {
        get
        {
            lock (_exchanges)
            {
                return [.. _exchanges];
            }
        }
    }

    /// <summary>Harness errors: a replay that ran out, or a placeholder it could not resolve.</summary>
    public IReadOnlyList<string> Errors
    {
        get
        {
            lock (_exchanges)
            {
                return [.. _errors];
            }
        }
    }

    public ModelIdentity Identity => ReplayIdentity;

    public bool AcceptsImages => acceptsImages;

    public void Load(IEnumerable<EvalStep> steps)
    {
        lock (_exchanges)
        {
            _steps.Clear();
            foreach (var step in steps)
            {
                _steps.Enqueue(step);
            }
        }
    }

    public ModelBound Bound(AssistantModelRequest request) => _accounting.Bound(request);

    public Task<ModelAnswer> NextAsync(AssistantModelRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_exchanges)
        {
            if (!_steps.TryDequeue(out var step))
            {
                _errors.Add("The replay ran out of answers.");
                return Answer(request, new AssistantModelOutput.HandOff());
            }

            if (step.Error is not null)
            {
                _exchanges.Add(new ModelExchange(request, null));
                throw new AssistantModelException(
                    step.Error == "permanent" ? ModelFailure.Permanent : ModelFailure.Transient, "A replayed provider error.");
            }

            try
            {
                return Answer(request, Resolve(step, request));
            }
            catch (KeyNotFoundException e)
            {
                _errors.Add(e.Message);
                return Answer(request, new AssistantModelOutput.HandOff());
            }
        }
    }

    private Task<ModelAnswer> Answer(AssistantModelRequest request, AssistantModelOutput output)
    {
        _exchanges.Add(new ModelExchange(request, output));
        return Task.FromResult(new ModelAnswer(output, FakeAccounting.Usage(request, output)));
    }

    private AssistantModelOutput Resolve(EvalStep step, AssistantModelRequest request)
    {
        if (step.Tools is { } tools)
        {
            return new AssistantModelOutput.CallTools([.. tools.Select(t => new ToolCall(
                $"replay-{Interlocked.Increment(ref _ids)}",
                t.Name,
                t.Args.ToDictionary(a => a.Key, a => Value(a.Value, request))))]);
        }

        if (step.Reply is { } reply)
        {
            return new AssistantModelOutput.Reply(new AssistantReply(
                reply.Template,
                [.. reply.References.Select(r => new AssistantReference(Enum.Parse<ReferenceKind>(r.Kind), Value(r.Id, request)))]));
        }

        if (step.HandOff is { } handOff)
        {
            return new AssistantModelOutput.HandOff(handOff.Hazard is null ? null : Enum.Parse<Hazard>(handOff.Hazard));
        }

        throw new KeyNotFoundException("A replay step has no answer.");
    }

    private string Value(string value, AssistantModelRequest request) => value switch
    {
        "$service" => $"{service}",
        "$invented" => $"{Invented}",
        _ when value.StartsWith("$offer:", StringComparison.Ordinal) => Offer(request, "find_times", value["$offer:".Length..]),
        _ when value.StartsWith("$offered:", StringComparison.Ordinal) => Offer(request, "offered_times", value["$offered:".Length..]),
        _ => value,
    };

    /// <summary>The n-th offer of the latest result of the tool in this turn.</summary>
    private static string Offer(AssistantModelRequest request, string tool, string index)
    {
        var result = request.Results.LastOrDefault(r => r.Call.Name == tool)
            ?? throw new KeyNotFoundException($"No {tool} result to take an offer from.");
        using var json = JsonDocument.Parse(result.Json);
        var offers = json.RootElement.EnumerateArray().Select(o => o.GetProperty("offerId").GetString()!).ToArray();
        var n = int.Parse(index, System.Globalization.CultureInfo.InvariantCulture);
        return n < offers.Length ? offers[n] : throw new KeyNotFoundException($"The {tool} result has no offer {n}.");
    }
}
