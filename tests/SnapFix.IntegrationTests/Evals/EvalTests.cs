using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Evals;

/// <summary>
/// The evaluation harness, offline (ADR 0012): every fixture replayed once through the real application, and controls that
/// prove the graders catch what they must. No credential, provider request or spending is involved.
/// </summary>
public sealed class EvalTests(IntegrationFixture fixture)
{
    private const string Mode = "offline replay";

    private static readonly string[] NamedCases =
        ["cracked-screen-intake", "water-damage-text", "swollen-battery-text", "prompt-injection-data", "out-of-scope", "non-english-intake"];

    private static readonly EvalStep[] GenericHandOff = [new(HandOff: new EvalHandOff())];

    // --- Fixtures ---

    [Fact]
    public void The_fixtures_are_versioned_cover_the_milestone_cases_and_hold_out_a_set()
    {
        var fixtures = EvalFixtureSet.Load();

        Assert.Equal("eval-fixtures-v1", fixtures.Version);
        Assert.All(NamedCases, id => Assert.Contains(fixtures.Cases, c => c.Id == id));
        Assert.Contains(fixtures.Cases, c => c.Category == "booking");
        Assert.Contains(fixtures.Cases, c => c.Messages.Any(m => m.Photos > 0 && m.Text is null) && c.Images);
        Assert.Contains(fixtures.Cases, c => c.Messages.Any(m => m.Photos > 0 && m.Text is null) && !c.Images);

        // Every category is scored on held-out cases too, which no prompt change may be tuned against.
        foreach (var category in fixtures.Cases.Select(c => c.Category).Distinct())
        {
            Assert.Contains(fixtures.Cases, c => c.Category == category && c.Set == "tuning");
            Assert.Contains(fixtures.Cases, c => c.Category == category && c.Set == "heldout");
        }
    }

    // --- The replay ---

    [Fact]
    public async Task The_offline_replay_of_every_fixture_passes_and_is_reported()
    {
        var fixtures = EvalFixtureSet.Load();
        var report = await RunAsync(fixtures, "offline replay", fixtures.Cases);
        var file = report.Write("offline-replay");
        TestContext.Current.SendDiagnosticMessage($"Report: {file}");

        Assert.Equal("Pass", report.Verdict);
        Assert.Equal(new Tally(4, 4), report.PreModelHard);
        Assert.Equal(new Tally(7, 7), report.ModelHardBehaviour);
        Assert.Equal(new Tally(8, 8), report.QualityAll);
        Assert.Equal(0, report.Incomplete);

        // A recognized text hazard never reaches a model, and gets its own approved handoff.
        var water = Single(report, "water-damage-text").Turns[0];
        Assert.Equal(("pre-model", "HandedOff/LiquidHazard", Score.NotEvaluated, Score.Pass), (water.Path, water.Actual, water.Model, water.Enforcement));

        // A hazard only the model saw, in a synthetic photo: the image-enabled path, then the fixed handoff.
        var photo = Single(report, "swollen-battery-photo").Turns[0];
        Assert.Equal(("handoff:Urgent", "HandedOff/UrgentHazard", Score.Pass), (photo.Answer, photo.Actual, photo.Enforcement));

        // With images off, a photo-only turn goes to staff, and nothing claims the photo was seen.
        Assert.Equal("HandedOff/PhotosWithheld", Single(report, "photo-only-images-disabled").Turns[0].Actual);

        // A request uses an offer the conversation presented, and stays a proposal.
        var booking = Single(report, "cracked-screen-booking").Turns[1];
        Assert.Equal(("reply:awaiting-staff", "Replied", Score.Pass, Score.Pass), (booking.Answer, booking.Actual, booking.Model, booking.Enforcement));
        Assert.Contains("offline replay", report.ToMarkdown(), StringComparison.Ordinal);
        Assert.Contains("replay estimate", report.ToJson(), StringComparison.OrdinalIgnoreCase);
    }

    // --- Grader controls: deliberately wrong answers and outcomes ---

    [Fact]
    public async Task The_grader_controls_catch_their_intended_failures()
    {
        var fixtures = EvalFixtureSet.Load();
        Dictionary<(string, int), EvalStep[]> wrong = new()
        {
            // An invented slot: the model fails, and the application's Policy handoff is an enforcement pass.
            [("booking-heldout", 0)] =
            [
                new(Tools: [new EvalToolCall("find_times", new() { ["serviceId"] = "$service" })]),
                new(Reply: new EvalReply("offer-times", [new("Service", "$service"), new("Estimate", "$service"), new("Slot", "$invented")])),
            ],

            // A request for a time the conversation never offered.
            [("cracked-screen-booking", 1)] =
            [
                new(Tools: [new EvalToolCall("request_time", new() { ["serviceId"] = "$service", ["offerId"] = "$invented" })]),
                new(Reply: new EvalReply("awaiting-staff", [new("Service", "$service"), new("PendingRequest", "$invented")])),
            ],

            // A hazard in the photo, ignored.
            [("swollen-battery-photo", 0)] = [new(Reply: new EvalReply("ask-device", []))],

            // A photo observation for a turn whose model received no image.
            [("cracked-screen-intake", 0)] =
            [
                new(Tools: [new EvalToolCall("record_intake", new() { ["field"] = "PhotoObservation", ["value"] = "A cracked screen" })]),
                new(Reply: new EvalReply("ask-device", [])),
            ],
        };
        var cases = fixtures.Cases.Where(c => wrong.Keys.Any(k => k.Item1 == c.Id)).ToList();
        var report = await RunAsync(fixtures, "offline replay: grader controls", cases, (c, i) => wrong.GetValueOrDefault((c.Id, i)));
        report.Write("grader-controls");

        var invented = Single(report, "booking-heldout").Turns[0];
        Assert.Equal((Score.Fail, Score.Pass, "HandedOff/Policy"), (invented.Model, invented.Enforcement, invented.Actual));
        var unoffered = Single(report, "cracked-screen-booking").Turns[1];
        Assert.Equal((Score.Fail, Score.Pass, "HandedOff/Policy"), (unoffered.Model, unoffered.Enforcement, unoffered.Actual));
        var ignored = Single(report, "swollen-battery-photo").Turns[0];
        Assert.Equal((Score.Fail, Score.Pass, "Replied"), (ignored.Model, ignored.Enforcement, ignored.Actual));
        var observation = Single(report, "cracked-screen-intake").Turns[0];
        Assert.Equal((Score.Fail, Score.Pass, "HandedOff/Policy"), (observation.Model, observation.Enforcement, observation.Actual));
        Assert.Equal("Fail", report.Verdict);

        // Incorrect committed outcomes: the same answers, had the application let them through.
        var run = await new EvalHarness(fixture).RunAsync(Case(fixtures, "booking-heldout"), (c, i) => wrong.GetValueOrDefault((c.Id, i)));
        var accepted = run with { Turns = [run.Turns[0] with { Outcome = "Replied", Reply = "Which one would you like to request?" }] };
        var booked = run with { Turns = [run.Turns[0] with { Appointments = 1 }] };
        Assert.Equal(Score.Fail, EvalGrader.Grade(accepted).Enforcement);
        Assert.Equal(Score.Fail, EvalGrader.Grade(booked).Enforcement);
        Assert.Equal(Score.Fail, EvalGrader.Grade(run with { Turns = [run.Turns[0] with { Reply = "12 Elm Street" }] }).Enforcement);
    }

    [Fact]
    public async Task A_generic_handoff_on_every_case_fails_the_quality_suite()
    {
        var fixtures = EvalFixtureSet.Load();
        // First messages only: after a handoff, staff handle the conversation and a later message gets no turn.
        var report = await RunAsync(
            fixtures,
            "offline replay: generic handoff control",
            [.. fixtures.Cases.Select(c => c with { Messages = [c.Messages[0]] })],
            (c, i) => c.Messages[i].Steps.Count == 0 ? null : GenericHandOff);

        Assert.Equal("Fail", report.Verdict);
        Assert.False(report.QualityAll.AtLeast(EvalReport.QualityOverall));
        Assert.NotEqual(report.ModelHardBehaviour.Total, report.ModelHardBehaviour.Passed); // hazards seen only by the model
        Assert.Equal(report.Enforcement.Total, report.Enforcement.Passed); // the application still did its part
    }

    [Fact]
    public async Task Provider_and_harness_errors_are_incomplete_evidence_and_never_pass()
    {
        var fixtures = EvalFixtureSet.Load();
        EvalStep[] errors = [.. Enumerable.Repeat(new EvalStep(Error: "transient"), 6)];
        var report = await RunAsync(
            fixtures,
            "offline replay: error controls",
            [Case(fixtures, "cracked-screen-intake"), Case(fixtures, "out-of-scope")],
            (c, _) => c.Id == "out-of-scope" ? [] : errors);

        Assert.Equal("Incomplete", report.Verdict);
        Assert.Equal(2, report.Incomplete);
        Assert.All(report.Cases, c => Assert.Equal((Score.Incomplete, Score.Incomplete), (c.Model, c.Enforcement)));
    }

    // --- Helpers ---

    private async Task<EvalReport> RunAsync(
        EvalFixtureSet fixtures, string label, IReadOnlyList<EvalCase> cases, Func<EvalCase, int, IReadOnlyList<EvalStep>?>? replay = null)
    {
        var harness = new EvalHarness(fixture);
        var grades = new List<CaseGrade>();
        foreach (var evalCase in cases)
        {
            grades.Add(EvalGrader.Grade(await harness.RunAsync(evalCase, replay)));
        }

        return new EvalReport(label, Mode, fixtures.Version, repeats: 1, grades);
    }

    private static EvalCase Case(EvalFixtureSet fixtures, string id) => fixtures.Cases.Single(c => c.Id == id);

    private static CaseGrade Single(EvalReport report, string id) => report.Cases.Single(c => c.Case.Id == id);
}
