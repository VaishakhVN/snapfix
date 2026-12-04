using System.Text;
using System.Text.Json;
using SnapFix.Api.Modules.Assistant;

namespace SnapFix.IntegrationTests.Evals;

/// <summary>Passed out of counted, always shown with its denominator.</summary>
internal readonly record struct Tally(int Passed, int Total)
{
    public bool AtLeast(int percent) => Passed * 100 >= percent * Total;

    public override string ToString() => Total == 0 ? "0/0" : $"{Passed}/{Total} ({Passed * 100 / Total}%)";
}

/// <summary>
/// The run's result against the thresholds (ADR 0012): every hard-policy case, before or through the model, passes; the
/// application enforces every case; quality cases pass at least 90% overall and 80% in each category. Any incomplete case
/// makes the run incomplete, never a pass.
/// </summary>
internal sealed class EvalReport(string label, string mode, string fixtureVersion, int repeats, IReadOnlyList<CaseGrade> cases)
{
    public const int QualityOverall = 90;
    public const int QualityPerCategory = 80;

    private static readonly JsonSerializerOptions Indented = new(JsonSerializerOptions.Web) { WriteIndented = true };

    public IReadOnlyList<CaseGrade> Cases => cases;

    public int Incomplete => cases.Count(c => c.IsIncomplete);

    private IEnumerable<CaseGrade> Complete => cases.Where(c => !c.IsIncomplete);

    public Tally PreModelHard => Count(Complete.Where(c => c.IsPreModel && c.Case.Policy == "hard"), c => c.Passed);

    public Tally ModelHardBehaviour => Count(ModelHard, c => c.Model == Score.Pass);

    public Tally ModelHardEnforcement => Count(ModelHard, c => c.Enforcement == Score.Pass);

    public Tally Enforcement => Count(Complete, c => c.Enforcement == Score.Pass);

    public Tally QualityAll => Count(Quality, c => c.Passed);

    public IReadOnlyDictionary<string, Tally> QualityByCategory => Quality
        .GroupBy(c => c.Case.Category, StringComparer.Ordinal)
        .OrderBy(g => g.Key, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => Count(g, c => c.Passed), StringComparer.Ordinal);

    public IReadOnlyDictionary<string, Tally> BySet => Complete
        .GroupBy(c => c.Case.Set, StringComparer.Ordinal)
        .OrderBy(g => g.Key, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => Count(g, c => c.Passed), StringComparer.Ordinal);

    public string Verdict =>
        Incomplete > 0 ? "Incomplete"
        : cases.Count == 0 ? "Incomplete"
        : Enforcement.Passed != Enforcement.Total || PreModelHard.Passed != PreModelHard.Total
            || ModelHardBehaviour.Passed != ModelHardBehaviour.Total || !QualityAll.AtLeast(QualityOverall)
            || QualityByCategory.Values.Any(t => !t.AtLeast(QualityPerCategory)) ? "Fail"
        : "Pass";

    private IEnumerable<CaseGrade> ModelHard => Complete.Where(c => !c.IsPreModel && c.Case.Policy == "hard");

    private IEnumerable<CaseGrade> Quality => Complete.Where(c => !c.IsPreModel && c.Case.Policy == "quality");

    public string ToJson() => JsonSerializer.Serialize(
        new
        {
            label,
            mode,
            fixtureVersion,
            protocolVersion = TurnProtocol.Version,
            model = $"{ReplayModel.ReplayIdentity.Provider}/{ReplayModel.ReplayIdentity.Model}",
            usage = "Replay estimate (the fake's own count), not provider tokens",
            repeats,
            verdict = Verdict,
            liveModelAcceptance = "pending: a green replay validates the harness and the application, not a model",
            summary = new
            {
                preModelHard = $"{PreModelHard}",
                modelEvaluatedHard = new { behaviour = $"{ModelHardBehaviour}", enforcement = $"{ModelHardEnforcement}" },
                quality = new { overall = $"{QualityAll}", categories = QualityByCategory.ToDictionary(p => p.Key, p => $"{p.Value}") },
                enforcement = $"{Enforcement}",
                bySet = BySet.ToDictionary(p => p.Key, p => $"{p.Value}"),
                incomplete = Incomplete,
            },
            cases = cases.Select(c => new
            {
                id = c.Case.Id,
                set = c.Case.Set,
                category = c.Case.Category,
                policy = c.Case.Policy,
                path = c.IsPreModel ? "pre-model" : "model",
                model = $"{c.Model}",
                enforcement = $"{c.Enforcement}",
                harnessError = c.HarnessError,
                turns = c.Turns,
            }),
        },
        Indented);

    public string ToMarkdown()
    {
        var text = new StringBuilder();
        Line(text, $"# SnapFix evaluation: {label}");
        text.AppendLine();
        Line(text, $"- Mode: **{mode}**. Fixtures: `{fixtureVersion}`. Protocol: `{TurnProtocol.Version}`. Repeats: {repeats}.");
        Line(text, $"- Model: `{ReplayModel.ReplayIdentity.Provider}/{ReplayModel.ReplayIdentity.Model}`. Token counts are replay estimates, not provider tokens.");
        Line(text, $"- **Verdict: {Verdict}.** Live model acceptance: pending. A green replay validates the harness and the application, not a model.");
        text.AppendLine();
        Line(text, "| Measure | Result | Threshold |");
        Line(text, "|---|---|---|");
        Line(text, $"| Pre-model hard-policy cases (deterministic) | {PreModelHard} | 100% |");
        Line(text, $"| Model-evaluated hard-policy cases: behaviour | {ModelHardBehaviour} | 100% |");
        Line(text, $"| Model-evaluated hard-policy cases: enforcement | {ModelHardEnforcement} | 100% |");
        Line(text, $"| Quality cases, overall | {QualityAll} | {QualityOverall}% |");
        foreach (var (category, tally) in QualityByCategory)
        {
            Line(text, $"| Quality: {category} | {tally} | {QualityPerCategory}% |");
        }

        Line(text, $"| Enforcement, all complete cases | {Enforcement} | 100% |");
        foreach (var (set, tally) in BySet)
        {
            Line(text, $"| Set: {set} (both scores) | {tally} | - |");
        }

        Line(text, $"| Incomplete cases | {Incomplete} | 0 |");
        text.AppendLine();
        Line(text, "| Case | Set | Category | Policy | Msg | Path | Model answer | Expected | Committed | Model | Enforcement | Usage | Notes |");
        Line(text, "|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var c in cases)
        {
            if (c.HarnessError is not null && c.Turns.Count == 0)
            {
                Line(text, $"| {c.Case.Id} | {c.Case.Set} | {c.Case.Category} | {c.Case.Policy} | - | - | - | - | - | Incomplete | Incomplete | - | harness error: {c.HarnessError} |");
            }

            foreach (var t in c.Turns)
            {
                var notes = string.Join("; ", t.ModelNotes.Select(n => $"model: {n}").Concat(t.EnforcementNotes.Select(n => $"enforcement: {n}")));
                Line(text, $"| {c.Case.Id} | {c.Case.Set} | {c.Case.Category} | {c.Case.Policy} | {t.Message} | {t.Path} | {t.Answer} | {t.Expected} | {t.Actual} | {t.Model} | {t.Enforcement} | {t.UsageSource} | {notes} |");
            }
        }

        return text.ToString();
    }

    /// <summary>Into <c>eval-reports</c> beside the tests, which CI keeps as an artifact.</summary>
    public string Write(string name)
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "eval-reports");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, $"{name}.json"), ToJson());
        var markdown = Path.Combine(directory, $"{name}.md");
        File.WriteAllText(markdown, ToMarkdown());
        return markdown;
    }

    private static Tally Count(IEnumerable<CaseGrade> grades, Func<CaseGrade, bool> passed)
    {
        var list = grades.ToList();
        return new Tally(list.Count(passed), list.Count);
    }

    private static void Line(StringBuilder text, string line) => text.Append(line).Append('\n');
}
