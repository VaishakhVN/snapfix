using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SnapFix.Api.Modules.Assistant;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Assistant.Model;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.UnitTests.Assistant;

public sealed class ReplyPolicyTests
{
    private static readonly Guid Screen = Guid.NewGuid();
    private static readonly Guid Port = Guid.NewGuid();
    private static readonly Guid Early = Guid.NewGuid();
    private static readonly Guid Late = Guid.NewGuid();
    private static readonly Guid PortOffer = Guid.NewGuid();
    private static readonly Guid Stale = Guid.NewGuid();
    private static readonly ServiceTerms ScreenTerms = new("Screen repair", 60, ServiceEstimate.Priced(50, 90, "EUR"));
    private static readonly ServiceTerms PortTerms = new("Port repair", 30, ServiceEstimate.Unpriced);

    private static readonly ResolvedFacts Facts = new(
        new Dictionary<Guid, ServiceTerms> { [Screen] = ScreenTerms, [Port] = PortTerms },
        new Dictionary<Guid, OfferFacts>
        {
            [Early] = Offer(Early, Screen, ScreenTerms, 10),
            [Late] = Offer(Late, Screen, ScreenTerms, 14),
            [PortOffer] = Offer(PortOffer, Port, PortTerms, 10),
            [Stale] = Offer(Stale, Screen, new ServiceTerms("Screen repair", 45, ServiceEstimate.Priced(50, 90, "EUR")), 16),
        },
        new Dictionary<Guid, OfferFacts> { [Early] = Offer(Early, Screen, ScreenTerms, 10) });

    [Fact]
    public void Text_is_rendered_only_from_the_facts()
    {
        Assert.Equal(
            "Screen repair\nThe shop's listed estimate: EUR 50.00 to 90.00. The shop confirms the final price.",
            Text("estimate", (ReferenceKind.Service, Screen), (ReferenceKind.Estimate, Screen)));
        Assert.Equal(
            "Port repair\nPrice on request. The shop confirms the final price.",
            Text("estimate", (ReferenceKind.Service, Port), (ReferenceKind.Estimate, Port)));
        Assert.Equal(
            """
            Screen repair
            The shop's listed estimate: EUR 50.00 to 90.00. The shop confirms the final price.
            These times are open now, and nothing is reserved yet:
            1. Monday, 1 June 2026, 10:00 (UTC+02:00) to 11:00 (UTC+02:00), Europe/Berlin
            2. Monday, 1 June 2026, 14:00 (UTC+02:00) to 15:00 (UTC+02:00), Europe/Berlin
            Which one would you like to request?
            """.ReplaceLineEndings("\n"),
            Text("offer-times", (ReferenceKind.Service, Screen), (ReferenceKind.Estimate, Screen), (ReferenceKind.Slot, Late), (ReferenceKind.Slot, Early)));
        Assert.Equal(
            """
            I've passed on your request to the shop's staff:
            Screen repair
            Monday, 1 June 2026, 10:00 (UTC+02:00) to 11:00 (UTC+02:00), Europe/Berlin
            It is waiting for their decision and is not an appointment yet.
            """.ReplaceLineEndings("\n"),
            Text("awaiting-staff", (ReferenceKind.Service, Screen), (ReferenceKind.PendingRequest, Early)));
        Assert.Equal(
            """
            Here are some safe first steps to try:
            1. Turn the media volume up and check that silent mode is off.
            2. Restart the phone and try again.
            Did that help?
            """.ReplaceLineEndings("\n"),
            Check("troubleshooting", new(ReferenceKind.Step, "phone.no-sound.restart"), new(ReferenceKind.Symptom, "phone.no-sound"), new(ReferenceKind.Step, "phone.no-sound.volume")).Text);
    }

    public static TheoryData<string, AssistantReference[], PolicyViolation> Refusals()
    {
        var unknown = Guid.NewGuid();
        return new()
        {
            { "confirmed", [], PolicyViolation.UnknownTemplate },
            { "GREETING", [], PolicyViolation.UnknownTemplate },
            // Wrong counts and kinds.
            { "greeting", [Ref(ReferenceKind.Service, Screen)], PolicyViolation.WrongReferences },
            { "estimate", [Ref(ReferenceKind.Service, Screen)], PolicyViolation.WrongReferences },
            { "estimate", [Ref(ReferenceKind.Service, Screen), Ref(ReferenceKind.Service, Port), Ref(ReferenceKind.Estimate, Screen)], PolicyViolation.WrongReferences },
            { "services", [Ref(ReferenceKind.Service, Screen), Ref(ReferenceKind.Service, Screen)], PolicyViolation.WrongReferences },
            { "awaiting-staff", [Ref(ReferenceKind.Service, Screen), Ref(ReferenceKind.Slot, Early)], PolicyViolation.WrongReferences },
            // Unknown: invented, or of another shop, conversation or time, which are not among the facts.
            { "services", [Ref(ReferenceKind.Service, unknown)], PolicyViolation.UnknownReference },
            { "services", [new(ReferenceKind.Service, "Screen repair")], PolicyViolation.UnknownReference },
            { "services", [Ref(ReferenceKind.Service, Screen), new(ReferenceKind.Service, Screen.ToString().ToUpperInvariant())], PolicyViolation.UnknownReference },
            { "estimate", [Ref(ReferenceKind.Service, Screen), Ref(ReferenceKind.Estimate, unknown)], PolicyViolation.UnknownReference },
            { "offer-times", [Ref(ReferenceKind.Service, Screen), Ref(ReferenceKind.Estimate, Screen), Ref(ReferenceKind.Slot, unknown)], PolicyViolation.UnknownReference },
            { "offer-times", [Ref(ReferenceKind.Service, Screen), Ref(ReferenceKind.Estimate, Screen), new(ReferenceKind.Slot, "2026-06-01T10:00")], PolicyViolation.UnknownReference },
            { "awaiting-staff", [Ref(ReferenceKind.Service, Screen), Ref(ReferenceKind.PendingRequest, Late)], PolicyViolation.UnknownReference },
            { "troubleshooting", [new(ReferenceKind.Symptom, "phone.no-sound"), new(ReferenceKind.Step, "open the case")], PolicyViolation.UnknownReference },
            { "troubleshooting", [new(ReferenceKind.Symptom, "phone.smoke"), new(ReferenceKind.Step, "phone.no-sound.volume")], PolicyViolation.UnknownReference },
            // Real, but not together.
            { "estimate", [Ref(ReferenceKind.Service, Screen), Ref(ReferenceKind.Estimate, Port)], PolicyViolation.MismatchedReferences },
            { "offer-times", [Ref(ReferenceKind.Service, Screen), Ref(ReferenceKind.Estimate, Screen), Ref(ReferenceKind.Slot, PortOffer)], PolicyViolation.MismatchedReferences },
            { "offer-times", [Ref(ReferenceKind.Service, Screen), Ref(ReferenceKind.Estimate, Screen), Ref(ReferenceKind.Slot, Stale)], PolicyViolation.MismatchedReferences },
            { "awaiting-staff", [Ref(ReferenceKind.Service, Port), Ref(ReferenceKind.PendingRequest, Early)], PolicyViolation.MismatchedReferences },
            { "troubleshooting", [new(ReferenceKind.Symptom, "phone.no-sound"), new(ReferenceKind.Step, "laptop.slow.restart")], PolicyViolation.MismatchedReferences },
        };
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void Anything_else_is_refused_and_has_no_text(string template, AssistantReference[] references, PolicyViolation expected) =>
        Assert.Equal(new PolicyResult(null, expected), Check(template, references));

    [Fact]
    public void A_text_that_a_channel_could_not_carry_is_refused()
    {
        var services = Enumerable.Range(0, 8).ToDictionary(_ => Guid.NewGuid(), _ => new ServiceTerms(new string('x', 300), 30, ServiceEstimate.Unpriced));
        var reply = new AssistantReply("services", [.. services.Keys.Select(id => Ref(ReferenceKind.Service, id))]);

        Assert.Equal(PolicyViolation.TooLong, ReplyPolicy.Check(reply, ResolvedFacts.None with { Services = services }).Violation);
    }

    [Fact]
    public void No_template_says_that_an_appointment_is_booked()
    {
        var offer = Offer(Early, Screen, ScreenTerms, 10);
        var filled = new CheckedReferences(
            [ScreenTerms], [offer], [offer], TroubleshootingLibrary.Symptoms[0].Steps);

        foreach (var template in ReplyTemplates.All)
        {
            Assert.DoesNotMatch(new Regex(@"\b(booked|scheduled|reserved for|confirmed|see you)\b", RegexOptions.IgnoreCase), template.Render(filled));
        }
    }

    [Fact]
    public void The_library_has_unique_IDs_and_no_risky_step()
    {
        var symptoms = TroubleshootingLibrary.Symptoms;
        var steps = symptoms.SelectMany(s => s.Steps).ToList();

        Assert.Equal(symptoms.Count, symptoms.DistinctBy(s => s.Id).Count());
        Assert.Equal(steps.Count, steps.DistinctBy(s => s.Id).Count());
        Assert.All(symptoms, s => Assert.All(s.Steps, step => Assert.StartsWith($"{s.Id}.", step.Id, StringComparison.Ordinal)));
        Assert.All(steps, s =>
        {
            Assert.Null(HazardDetector.Detect(s.Text));
            Assert.DoesNotMatch(new Regex(@"\b(open|remove|screw|reset|erase|charg\w*|insert)\b", RegexOptions.IgnoreCase), s.Text);
        });
    }

    [Theory]
    [InlineData(null, "false", false)]
    [InlineData("", "true", false)]
    [InlineData("Fake", "true", true)]
    public void A_model_exists_only_if_configured(string? provider, string simulator, bool expected)
    {
        using var services = Configure(provider, simulator).BuildServiceProvider();

        Assert.Equal(expected, services.GetService<IAssistantModel>() is FakeAssistantModel);
    }

    [Theory]
    [InlineData("Fake", "false")]
    [InlineData("Fake", null)]
    [InlineData("Other", "true")]
    public void The_fake_needs_the_simulator_and_nothing_else_is_a_provider(string provider, string? simulator) =>
        Assert.Throws<InvalidOperationException>(() => Configure(provider, simulator));

    private static ServiceCollection Configure(string? provider, string? simulator)
    {
        var services = new ServiceCollection();
        services.AddAssistantModule(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Assistant:Provider"] = provider,
            ["Simulator:Enabled"] = simulator,
        }).Build());
        return services;
    }

    private static PolicyResult Check(string template, params AssistantReference[] references) =>
        ReplyPolicy.Check(new AssistantReply(template, references), Facts);

    private static string? Text(string template, params (ReferenceKind Kind, Guid Id)[] references) =>
        Check(template, [.. references.Select(r => Ref(r.Kind, r.Id))]).Text;

    private static AssistantReference Ref(ReferenceKind kind, Guid id) => new(kind, id.ToString());

    private static OfferFacts Offer(Guid id, Guid service, ServiceTerms terms, int hour)
    {
        var start = new DateTimeOffset(2026, 6, 1, hour, 0, 0, TimeSpan.FromHours(2));
        return new OfferFacts(id, service, new BookingInterval(start, start.AddMinutes(60), "Europe/Berlin"), terms);
    }
}
