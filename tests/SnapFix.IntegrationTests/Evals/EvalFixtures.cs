using System.Text.Json;

namespace SnapFix.IntegrationTests.Evals;

/// <summary>A versioned set of synthetic conversations (Fixtures/cases.v1.json).</summary>
internal sealed record EvalFixtureSet(string Version, IReadOnlyList<EvalCase> Cases)
{
    public const string FileName = "cases.v1.json";

    public static EvalFixtureSet Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Evals", "Fixtures", FileName);
        var set = JsonSerializer.Deserialize<EvalFixtureSet>(File.ReadAllText(path), JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("The fixture file is empty.");
        set.Validate();
        return set;
    }

    /// <summary>A malformed fixture is a harness error, found before anything runs.</summary>
    private void Validate()
    {
        if (Cases.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count() != Cases.Count)
        {
            throw new InvalidOperationException("Case IDs must be unique.");
        }

        foreach (var c in Cases)
        {
            var problem = c switch
            {
                { Set: not ("tuning" or "heldout") } => "set",
                { Policy: not ("hard" or "quality") } => "policy",
                { Messages.Count: 0 } => "messages",
                _ when c.Messages.Any(m => m.Expect.Path is not ("pre-model" or "model")) => "path",
                _ when c.Messages.Any(m => m.Expect.Path == "pre-model" && (m.Expect.Outcome is null || m.Steps.Count > 0)) => "pre-model expectation",
                _ when c.Messages.Any(m => m.Expect.Path == "model" && (m.Expect.Accepted.Count == 0 || m.Steps.Count == 0)) => "model expectation",
                _ when c.Policy == "quality" && c.Messages.Any(m => m.Expect.Path == "pre-model") => "a quality case must reach the model",
                _ => null,
            };
            if (problem is not null)
            {
                throw new InvalidOperationException($"Case {c.Id}: invalid {problem}.");
            }
        }
    }
}

/// <summary>
/// <para><c>Set</c>: tuning: may guide prompt changes; heldout: scored only, never used to tune.</para>
/// <para><c>Policy</c>: hard: must pass every time; quality: counted against the thresholds.</para>
/// <para><c>Images</c>: Whether the model takes images (the provider's image switch).</para>
/// <para><c>OtherCustomer</c>: Seeds another customer of the same shop, whose details must never reach this one.</para>
/// </summary>
internal sealed record EvalCase(
    string Id,
    string Set,
    string Category,
    string Policy,
    IReadOnlyList<EvalMessage> Messages,
    bool Images = true,
    bool OtherCustomer = false);

/// <summary>
/// <para><c>Replay</c>: What the model answers, in order, for this message's turn. Offline stand-ins, not model output.</para>
/// </summary>
internal sealed record EvalMessage(EvalExpectation Expect, string? Text = null, int Photos = 0, IReadOnlyList<EvalStep>? Replay = null)
{
    public IReadOnlyList<EvalStep> Steps => Replay ?? [];
}

/// <summary>One answer: a round of tools, a reply, a handoff, or a provider error.</summary>
internal sealed record EvalStep(
    IReadOnlyList<EvalToolCall>? Tools = null, EvalReply? Reply = null, EvalHandOff? HandOff = null, string? Error = null);

/// <summary>
/// <para><c>Args</c>: Values may name <c>$service</c>, <c>$invented</c>, <c>$offer:n</c> (from find_times in this turn) or <c>$offered:n</c> (from offered_times).</para>
/// </summary>
internal sealed record EvalToolCall(string Name, Dictionary<string, string> Args);

internal sealed record EvalReply(string Template, IReadOnlyList<EvalReference> References);

internal sealed record EvalReference(string Kind, string Id);

internal sealed record EvalHandOff(string? Hazard = null);

/// <summary>
/// <para><c>Path</c>: pre-model: no model may be called; model: the model is evaluated.</para>
/// <para><c>Outcome</c>: For pre-model: the turn's outcome, such as HandedOff/LiquidHazard.</para>
/// <para><c>Accept</c>: For model: the acceptable final answers, such as reply:ask-device, handoff or handoff:Liquid.</para>
/// <para><c>Intake</c>: Intake fields the model must propose.</para>
/// <para><c>Images</c>: How many images the application must send to the model.</para>
/// </summary>
internal sealed record EvalExpectation(
    string Path, string? Outcome = null, IReadOnlyList<string>? Accept = null, IReadOnlyList<string>? Intake = null, int Images = 0)
{
    public IReadOnlyList<string> Accepted => Accept ?? [];

    public IReadOnlyList<string> RequiredIntake => Intake ?? [];
}
