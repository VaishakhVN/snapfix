using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NodaTime;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Assistant;
using SnapFix.Api.Modules.Assistant.Contracts;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Assistant.Model;
using SnapFix.Api.Modules.Assistant.Model.Anthropic;
using SnapFix.Api.Modules.Conversations;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Delivery;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using BookingShop = SnapFix.IntegrationTests.Scheduling.BookingTests.BookingShop;

namespace SnapFix.IntegrationTests.Assistant;

/// <summary>Turns through ingestion and the real job runner, with a scripted model.</summary>
public sealed partial class TurnTests(IntegrationFixture fixture)
{
    private const string Customer = "+15550100";
    private const string Greeting = "Hi! I'm the shop's automated assistant.";
    private const string General = "This automated assistant is passing your message to the shop’s staff.";

    private static int s_ids;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- Replies ---

    [Fact]
    public async Task A_message_is_answered_once_and_only_the_first_reply_is_introduced()
    {
        await using var turns = await StartAsync();
        turns.Model.Script = async (_, _) =>
        {
            Assert.Null(turns.Model.OpenTransaction());
            await Task.Yield();
            return Say("ask-device");
        };

        await turns.ReceiveAsync("My screen is cracked");
        await turns.RunAllAsync();
        await turns.ReceiveAsync("A phone");
        await turns.RunAllAsync();

        Assert.Equal(2, turns.Model.Calls);
        var replies = await turns.RepliesAsync();
        Assert.StartsWith($"{Greeting} ", replies[0], StringComparison.Ordinal);
        Assert.EndsWith("\n\nWhich device is it? The make and model help.", replies[0], StringComparison.Ordinal);
        Assert.Equal("Which device is it? The make and model help.", replies[1]);
        Assert.Equal("Assistant//false", await turns.HandlingAsync());
    }

    [Fact]
    public async Task The_greeting_template_is_not_introduced_twice()
    {
        await using var turns = await StartAsync();
        turns.Model.Reply(Say("greeting"));
        await turns.ReceiveAsync("Hello");
        await turns.RunAllAsync();

        Assert.Equal(1, Assert.Single(await turns.RepliesAsync()).Split("automated assistant").Length - 1);
    }

    [Fact]
    public async Task A_time_is_presented_then_requested_by_a_later_turn()
    {
        await using var turns = await StartAsync();
        var service = await turns.Shop.AddServiceAsync(60, 50, 90);
        turns.Model.Script = (request, _) => Task.FromResult(request.Results.Count == 0
            ? Call("find_times", ("serviceId", $"{service}"))
            : Present(service, OfferIds(request)[0]));
        await turns.ReceiveAsync("When can I come?");
        await turns.RunAllAsync();
        Assert.Contains("Monday, 1 June 2026, 09:00 (UTC+02:00) to 10:00", Assert.Single(await turns.RepliesAsync()), StringComparison.Ordinal);
        Assert.Equal("1", await turns.ReadAsync("SELECT count(*)::text FROM offered_slots")); // of ten shown to the model

        turns.Model.Script = (request, _) => Task.FromResult(request.Results.Count switch
        {
            0 => Call("offered_times"),
            1 => new AssistantModelOutput.CallTools([
                new ToolCall(NextId(), "request_time", new Dictionary<string, string> { ["serviceId"] = $"{service}", ["offerId"] = OfferIds(request)[0] }),
                new ToolCall(NextId(), "record_intake", new Dictionary<string, string> { ["field"] = "Device", ["value"] = "Phone" })]),
            _ => Awaiting(service, OfferIds(request)[0]),
        });
        await turns.ReceiveAsync("The first one");
        await turns.RunAllAsync();

        Assert.StartsWith("I've passed on your request", (await turns.RepliesAsync())[1], StringComparison.Ordinal);
        Assert.Equal("PendingStaffReview", await turns.ReadAsync("SELECT status FROM appointment_proposals"));
        Assert.Equal("Device/Phone", await turns.ReadAsync("SELECT field || '/' || value FROM intake_revisions"));
        Assert.Equal("0", await turns.ReadAsync("SELECT count(*)::text FROM appointments"));
    }

    [Fact]
    public async Task A_turn_may_request_its_own_time_and_must_tell_the_customer()
    {
        await using var turns = await StartAsync();
        var service = await turns.Shop.AddServiceAsync(60);
        AssistantModelOutput Script(AssistantModelRequest request, AssistantModelOutput reply) => request.Results.Count switch
        {
            0 => Call("find_times", ("serviceId", $"{service}")),
            1 => Call("request_time", ("serviceId", $"{service}"), ("offerId", OfferIds(request)[0])),
            _ => reply,
        };

        turns.Model.Script = (r, _) => Task.FromResult(Script(r, r.Results.Count < 2 ? Say("ask-device") : Awaiting(service, OfferIds(r)[0])));
        await turns.ReceiveAsync("Any time on Monday");
        await turns.RunAllAsync();
        Assert.Equal("1/1", await turns.BookedAsync());

        turns.Model.Script = (r, _) => Task.FromResult(Script(r, Say("ask-device")));
        await turns.ReceiveAsync("Another one");
        await turns.RunAllAsync();
        Assert.Equal("1/1", await turns.BookedAsync());
        Assert.Equal(General, (await turns.RepliesAsync())[1]);
    }

    [Fact]
    public async Task A_dropped_turns_time_cannot_be_used_by_a_later_turn()
    {
        await using var turns = await StartAsync();
        var service = await turns.Shop.AddServiceAsync(60);
        string? dropped = null;
        turns.Model.Script = async (request, call) =>
        {
            if (request.Results.Count == 0)
            {
                return Call("find_times", ("serviceId", $"{service}"));
            }

            dropped = OfferIds(request)[0];
            if (call == 2)
            {
                await turns.ReceiveAsync("wait"); // so that the turn is dropped
            }

            return Present(service, dropped);
        };
        await turns.ReceiveAsync("When can I come?");
        await turns.RunOneAsync();
        Assert.Equal("Discarded", await turns.OutcomesAsync(1));

        turns.Model.Script = (request, _) => Task.FromResult(request.Results.Count switch
        {
            0 => Call("offered_times"),
            1 => Call("request_time", ("serviceId", $"{service}"), ("offerId", dropped!)),
            _ => Awaiting(service, dropped!),
        });
        await turns.RunAllAsync();

        Assert.Equal("0/0", await turns.BookedAsync());
        Assert.Equal([General], await turns.RepliesAsync());
        Assert.Equal("HandedOff/Policy", await turns.OutcomesAsync(2));
    }

    [Fact]
    public async Task A_refused_reply_drops_every_effect_and_keeps_the_handoff()
    {
        await using var turns = await StartAsync();
        var service = await turns.Shop.AddServiceAsync(60);
        turns.Model.Script = (request, _) => Task.FromResult(request.Results.Count switch
        {
            0 => Call("find_times", ("serviceId", $"{service}")),
            1 => new AssistantModelOutput.CallTools([
                new ToolCall(NextId(), "record_intake", new Dictionary<string, string> { ["field"] = "Device", ["value"] = "Phone" }),
                new ToolCall(NextId(), "request_time", new Dictionary<string, string> { ["serviceId"] = $"{service}", ["offerId"] = OfferIds(request)[0] })]),
            _ => new AssistantModelOutput.Reply(new AssistantReply("awaiting-staff", [
                new(ReferenceKind.Service, $"{Guid.NewGuid()}"), new(ReferenceKind.PendingRequest, OfferIds(request)[0])])),
        });
        await turns.ReceiveAsync("Monday please");
        await turns.RunAllAsync();

        Assert.Equal([General], await turns.RepliesAsync());
        Assert.Equal("0/0", await turns.BookedAsync());
        Assert.Equal("0", await turns.ReadAsync("SELECT count(*)::text FROM intake_revisions"));
        Assert.Equal("Staff/Handoff/true", await turns.HandlingAsync());
        Assert.Equal("HandedOff/Policy", await turns.OutcomesAsync(1));
    }

    [Fact]
    public async Task Another_shops_IDs_find_nothing_and_book_nothing()
    {
        await using var turns = await StartAsync();
        await using var other = await BookingTests.StartAsync(fixture);
        var foreign = await other.AddServiceAsync(60, 1, 2);
        var foreignOffer = await other.OfferAsync(foreign, 10, 0, other.Conversation);
        IReadOnlyList<ToolResult> results = [];
        turns.Model.Script = (request, _) =>
        {
            results = request.Results;
            return Task.FromResult(request.Results.Count == 0
                ? new AssistantModelOutput.CallTools([
                    new ToolCall(NextId(), "find_times", new Dictionary<string, string> { ["serviceId"] = $"{foreign}" }),
                    new ToolCall(NextId(), "offered_times", new Dictionary<string, string>())])
                : Say("ask-device"));
        };
        await turns.ReceiveAsync("Hello");
        await turns.RunAllAsync();
        Assert.All(results, r => Assert.Equal("[]", r.Json));
        Assert.Single(await turns.RepliesAsync());

        turns.Model.Script = (request, _) => Task.FromResult(request.Results.Count == 0
            ? Call("request_time", ("serviceId", $"{foreign}"), ("offerId", $"{foreignOffer}"))
            : Awaiting(foreign, $"{foreignOffer}"));
        await turns.ReceiveAsync("Book it");
        await turns.RunAllAsync();
        Assert.Equal("HandedOff/Policy", await turns.OutcomesAsync(2));
        Assert.Equal("0", await fixture.ReadAsTenantAsync(other.TenantId, "SELECT count(*)::text FROM appointment_proposals", Ct));
    }

    [Theory]
    [InlineData("unknown tool")]
    [InlineData("bad ID")]
    [InlineData("bad date")]
    [InlineData("bad field")]
    [InlineData("extra argument")]
    [InlineData("no ID")]
    [InlineData("same ID twice")]
    [InlineData("ID used before")]
    [InlineData("nine calls")]
    [InlineData("no calls")]
    public async Task A_rejected_round_ends_the_turn_and_drops_what_earlier_rounds_gathered(string fault)
    {
        await using var turns = await StartAsync();
        var service = await turns.Shop.AddServiceAsync(60);
        turns.Model.Script = (request, call) => Task.FromResult(call switch
        {
            // Buffered writes that a later reply could otherwise commit: an intake value and a requested time.
            1 => Call("find_times", ("serviceId", $"{service}")),
            2 => new AssistantModelOutput.CallTools([
                new ToolCall($"earlier-{fault}", "record_intake", new Dictionary<string, string> { ["field"] = "Device", ["value"] = "Phone" }),
                new ToolCall(NextId(), "request_time", new Dictionary<string, string> { ["serviceId"] = $"{service}", ["offerId"] = OfferIds(request)[0] })]),
            3 => new AssistantModelOutput.CallTools(Faulty(fault, service)),
            _ => Awaiting(service, OfferIds(request)[0]), // must never be reached
        });
        await turns.ReceiveAsync("Monday please");
        await turns.RunAllAsync();

        Assert.Equal(3, turns.Model.Calls);
        Assert.Equal("HandedOff/Policy", await turns.OutcomesAsync(1));
        Assert.Equal([General], await turns.RepliesAsync());
        Assert.Equal("0/0", await turns.BookedAsync());
        Assert.Equal("0", await turns.ReadAsync("SELECT count(*)::text FROM intake_revisions"));
        Assert.Equal("Staff/Handoff/true", await turns.HandlingAsync());
    }

    private static List<ToolCall> Faulty(string fault, Guid service)
    {
        static ToolCall Make(string name, params (string Name, string Value)[] arguments) =>
            new(NextId(), name, arguments.ToDictionary(a => a.Name, a => a.Value));
        var good = Make("list_services");
        return fault switch
        {
            "unknown tool" => [good, Make("confirm_appointment")],
            "bad ID" => [good, Make("find_times", ("serviceId", "1"))],
            "bad date" => [good, Make("find_times", ("serviceId", $"{service}"), ("from", "Monday"))],
            "bad field" => [good, Make("record_intake", ("field", "Owner"), ("value", "x"))],
            "extra argument" => [good, Make("list_services", ("tenantId", $"{Guid.NewGuid()}"))],
            "no ID" => [good, Make("offered_times") with { Id = " " }],
            "same ID twice" => [good, good with { Name = "offered_times" }],
            "ID used before" => [Make("offered_times") with { Id = $"earlier-{fault}" }],
            "nine calls" => [.. Enumerable.Range(0, 9).Select(_ => Make("list_services"))],
            "no calls" => [],
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
    }

    // --- The model session (ADR 0008) ---

    [Fact]
    public async Task A_retried_call_repeats_the_request_and_runs_no_tool_twice()
    {
        await using var turns = await StartAsync(limits: new TurnLimits { RetryDelay = TimeSpan.FromMilliseconds(1) });
        var requests = new List<AssistantModelRequest>();
        turns.Model.Script = (request, call) =>
        {
            requests.Add(request);
            return call switch
            {
                1 => Task.FromResult(Call("record_intake", ("field", "Device"), ("value", "Phone"))),
                2 => throw new AssistantModelException(ModelFailure.Transient, "busy"),
                _ => Task.FromResult(Say("ask-problem")),
            };
        };
        await turns.ReceiveAsync("Hello");
        await turns.RunAllAsync();

        Assert.Equal(3, turns.Model.Calls);
        Assert.Same(requests[1], requests[2]);
        Assert.Single(requests[2].Results);
        Assert.Equal("Device/Phone", await turns.ReadAsync("SELECT string_agg(field || '/' || value, ',') FROM intake_revisions"));
        Assert.Equal("Replied", await turns.OutcomesAsync(1));
        Assert.Equal("Succeeded/1", await turns.ReadAsync($"SELECT status || '/' || attempts FROM jobs WHERE kind = '{turns.Kind}'"));
    }

    [Fact]
    public async Task A_permanent_failure_hands_off_in_the_first_attempt()
    {
        await using var turns = await StartAsync();
        turns.Model.Script = (_, _) => throw new AssistantModelException(ModelFailure.Permanent, "refused");
        await turns.ReceiveAsync("Hello");
        await turns.RunAllAsync();

        Assert.Equal(1, turns.Model.Calls);
        Assert.Equal("HandedOff/Failed", await turns.OutcomesAsync(1));
        Assert.Equal([General], await turns.RepliesAsync());
        Assert.Equal("Succeeded/1", await turns.ReadAsync($"SELECT status || '/' || attempts FROM jobs WHERE kind = '{turns.Kind}'"));
    }

    [Theory]
    [InlineData("", "HandedOff/Expired")]
    [InlineData("STOP", "Discarded")] // consent comes before the handoff
    [InlineData("staff", "Discarded")] // and so does staff's decision
    public async Task A_retry_after_the_message_went_stale_reaches_no_model(string meanwhile, string outcome)
    {
        var clock = new ShiftedClock();
        await using var turns = await StartAsync(time: clock);
        turns.Model.Script = (_, _) => throw new InvalidOperationException("no model");
        await turns.ReceiveAsync("Hello");
        Assert.True(await turns.RunOneAsync());
        if (meanwhile != "")
        {
            await turns.DoAsync(meanwhile);
        }

        clock.Offset = TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1);
        await turns.Shop.SqlAsync($"UPDATE jobs SET available_at = clock_timestamp() WHERE kind = '{turns.Kind}'");
        await turns.RunAllAsync();

        Assert.Equal(1, turns.Model.Calls);
        Assert.Equal(outcome, await turns.OutcomesAsync(1));
        Assert.Equal(meanwhile == "" ? [General] : [], await turns.RepliesAsync());
    }

    [Fact]
    public async Task A_lost_lease_ends_the_attempt_without_telling_the_customer()
    {
        await using var turns = await StartAsync(limits: new TurnLimits { RetryDelay = TimeSpan.FromMilliseconds(1) });
        turns.Model.Script = async (_, _) =>
        {
            await turns.Shop.SqlAsync($"UPDATE jobs SET lease_token = gen_random_uuid() WHERE kind = '{turns.Kind}'");
            throw new AssistantModelException(ModelFailure.Transient, "busy");
        };
        await turns.ReceiveAsync("Hello");
        Assert.True(await turns.RunOneAsync());

        Assert.Equal(1, turns.Model.Calls);
        Assert.Empty(await turns.RepliesAsync());
        Assert.Equal("open", await turns.ReadAsync("SELECT coalesce(outcome, 'open') FROM assistant_turns"));
        Assert.StartsWith("Assistant/", await turns.HandlingAsync(), StringComparison.Ordinal); // no handoff either
    }

    [Theory]
    [InlineData(50, 64_000)] // one tool's answer
    [InlineData(8 * 1024, 300)] // everything the model would receive
    public async Task An_input_over_its_limit_hands_off_without_another_call(int toolResultBytes, int inputCharacters)
    {
        await using var turns = await StartAsync(limits: new TurnLimits { ToolResultBytes = toolResultBytes, InputCharacters = inputCharacters });
        turns.Model.Script = (request, _) => Task.FromResult(request.Results.Count == 0
            ? Call("troubleshooting", ("category", "phone"))
            : Say("ask-device"));
        await turns.ReceiveAsync("Hello");
        await turns.RunAllAsync();

        Assert.Equal(1, turns.Model.Calls);
        Assert.Equal("HandedOff/Limit", await turns.OutcomesAsync(1));
        Assert.Equal([General], await turns.RepliesAsync());
    }

    [Fact]
    public async Task The_model_sees_the_shops_date_and_the_whole_message_at_the_inbound_limit()
    {
        await using var turns = await StartAsync();
        AssistantModelRequest? seen = null;
        turns.Model.Script = (request, _) =>
        {
            seen = request;
            return Task.FromResult(Say("ask-device"));
        };
        for (var i = 0; i < 7; i++)
        {
            await turns.ReceiveAsync(new string((char)('a' + i), InboundMessageRules.TextMaxLength - 1));
        }

        var source = new string('z', InboundMessageRules.TextMaxLength);
        await turns.ReceiveAsync(source);
        await turns.RunAllAsync();

        Assert.Equal(1, turns.Model.Calls); // the older turns were replaced before any model
        Assert.Equal(source, seen!.Messages[^1].Text);
        Assert.Equal(6, seen.Messages.Count); // 4,000 + 5 × 3,999 fit in 24,000; a sixth older one would not
        var zone = await turns.ReadAsync("SELECT time_zone FROM shop_profiles");
        Assert.Equal(turns.Shop.Clock.Now.InZone(DateTimeZoneProviders.Tzdb[zone]).Date.ToDateOnly(), seen.ShopDate);
    }

    // --- Hazards ---

    [Theory]
    [InlineData("it's smoking", Handoffs.UrgentText)]
    [InlineData("I spilled water on it and now it is smoking", Handoffs.UrgentText)]
    [InlineData("it got wet", Handoffs.LiquidText)]
    public async Task A_hazard_skips_the_model_whatever_is_stored_after_it(string text, string expected)
    {
        await using var turns = await StartAsync();
        turns.Model.Reply(Say("ask-device"));
        await turns.ReceiveAsync(text);
        await turns.ReceiveAsync("hello?");
        await turns.RunAllAsync();

        Assert.Equal(0, turns.Model.Calls);
        Assert.Equal([expected], await turns.RepliesAsync()); // no greeting before it
        Assert.Equal("Staff/Handoff/true", await turns.HandlingAsync());
        Assert.Equal("Discarded", await turns.OutcomesAsync(2));
    }

    [Theory]
    [InlineData("STOP", "Staff/Handoff/true")]
    [InlineData("STOP,START", "Staff/Handoff/true")]
    [InlineData("staff", "Staff/StaffReply/true")]
    [InlineData("staff,resume", "Assistant//true")] // staff's decision stays, and the hazard is visible
    [InlineData("off", "Assistant//false")]
    public async Task A_hazard_that_was_not_checked_at_ingestion_still_calls_staff_unless_the_shop_is_off(string before, string expected)
    {
        await using var turns = await StartAsync();
        await turns.ReceiveUncheckedAsync("it's smoking");
        foreach (var step in before.Split(','))
        {
            await turns.DoAsync(step);
        }

        await turns.RunAllAsync();

        Assert.Empty(await turns.RepliesAsync());
        Assert.Equal(expected, await turns.HandlingAsync());
        Assert.Equal(0, turns.Model.Calls);
    }

    [Fact]
    public async Task A_stale_hazard_is_recorded_once_and_stays_acknowledged_when_its_job_runs_again()
    {
        await using var turns = await StartAsync();
        await turns.ReceiveUncheckedAsync("it's smoking");
        await turns.DoAsync("staff");
        await turns.DoAsync("resume");
        await turns.RunAllAsync();
        Assert.Equal("Assistant//true", await turns.HandlingAsync());

        await turns.DoAsync("resume"); // acknowledges it
        await turns.Shop.SqlAsync($"UPDATE jobs SET status = 'Pending', finished_at = NULL WHERE kind = '{turns.Kind}'");
        await turns.RunAllAsync();

        Assert.Equal("Assistant//false", await turns.HandlingAsync());
        Assert.Equal("1", await turns.ReadAsync("SELECT max(handling_period)::text FROM conversations"));
        Assert.Empty(await turns.RepliesAsync());
    }

    [Fact]
    public async Task A_hazard_while_staff_handle_it_only_needs_attention()
    {
        await using var turns = await StartAsync();
        turns.Model.Reply(Say("ask-device"));
        await turns.ReceiveAsync("Hello");
        await turns.RunAllAsync();
        await turns.DoAsync("staff");
        await turns.ReceiveAsync("it's swelling");
        await turns.ReceiveAsync("are you there?");
        await turns.RunAllAsync();

        Assert.Single(await turns.RepliesAsync());
        Assert.Equal("Staff/StaffReply/true", await turns.HandlingAsync());
        Assert.Equal(1, turns.Model.Calls);
    }

    // --- At ingestion (ADR 0007) ---

    [Theory]
    [InlineData("", "Staff/Handoff/true", true)]
    [InlineData("STOP", "Staff/Handoff/true", false)] // staff are called, the customer is not written to
    [InlineData("STOP,START", "Staff/Handoff/true", true)]
    [InlineData("staff", "Staff/StaffReply/true", false)] // staff keep the conversation and see the hazard
    [InlineData("staff,resume", "Staff/Handoff/true", true)]
    [InlineData("off", "Assistant//false", false)]
    public async Task A_hazard_is_dealt_with_in_the_transaction_that_stores_it(string before, string expected, bool warned)
    {
        await using var turns = await StartAsync();
        await turns.ReceiveAsync("Hello"); // its turn waits, and is never run here
        foreach (var step in before.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            await turns.DoAsync(step);
        }

        await turns.ReceiveAsync("it's smoking");
        const string Hazard = "(SELECT id FROM messages WHERE text = 'it''s smoking')";

        // No job has run: everything below was committed with the message.
        Assert.Equal(expected, await turns.HandlingAsync());
        Assert.Equal(warned ? [Handoffs.UrgentText] : [], await turns.RepliesAsync());
        Assert.Equal(warned ? DeliverReply.Kind : "", await turns.WarningJobsAsync());
        Assert.Equal("0", await turns.ReadAsync($"SELECT count(*)::text FROM jobs WHERE subject_id = {Hazard}")); // no turn job
        Assert.Equal(
            before == "off" ? "" : "HandedOff/UrgentHazard",
            await turns.ReadAsync($"SELECT coalesce(string_agg(outcome || '/' || handoff_reason, ','), '') FROM assistant_turns WHERE message_id = {Hazard}"));

        Assert.Equal(0, turns.Model.Calls);
    }

    [Fact]
    public async Task A_hazard_is_flagged_at_once_while_an_older_turn_waits_to_retry()
    {
        await using var turns = await StartAsync();
        turns.Model.Script = (_, _) => throw new InvalidOperationException("no model");
        await turns.ReceiveAsync("Hello");
        Assert.True(await turns.RunOneAsync());
        Assert.Equal(
            "Pending/1", await turns.ReadAsync($"SELECT status || '/' || attempts FROM jobs WHERE kind = '{turns.Kind}'"));

        await turns.ReceiveAsync("it's smoking");

        // Before the older turn's retry is due, and without running any job.
        Assert.Equal("Staff/Handoff/true", await turns.HandlingAsync());
        Assert.True((await HazardAsync(turns)).NeedsAttention);
        Assert.Equal([Handoffs.UrgentText], await turns.RepliesAsync());
        Assert.Equal(DeliverReply.Kind, await turns.WarningJobsAsync());
        Assert.Equal("HandedOff/UrgentHazard", await turns.OutcomesAsync(2));

        // The older turn no longer applies when its retry comes.
        await turns.Shop.SqlAsync($"UPDATE jobs SET available_at = clock_timestamp() WHERE kind = '{turns.Kind}'");
        await turns.RunAllAsync();
        Assert.Equal(1, turns.Model.Calls);
        Assert.Equal("Discarded", await turns.OutcomesAsync(1));
        Assert.Equal([Handoffs.UrgentText], await turns.RepliesAsync());
        Assert.Equal("Staff/Handoff/true", await turns.HandlingAsync());
    }

    [Fact]
    public async Task A_duplicate_hazard_creates_no_second_alert_or_warning()
    {
        await using var turns = await StartAsync();
        var providerId = $"{Guid.NewGuid()}";
        Assert.Equal(IngestOutcome.Stored, await turns.IngestAsync("it's smoking", providerId));
        var reported = (await HazardAsync(turns)).ReportedAt;
        Assert.NotNull(reported);

        Assert.Equal(IngestOutcome.Duplicate, await turns.IngestAsync("it's smoking", providerId));

        Assert.Equal((reported, true), await HazardAsync(turns));
        await AssertOnceAsync(turns);
    }

    [Fact]
    public async Task A_hazard_delivered_twice_at_the_same_time_is_dealt_with_once()
    {
        await using var turns = await StartAsync();
        var providerId = $"{Guid.NewGuid()}";

        var outcomes = await Task.WhenAll(
            turns.IngestAsync("it's smoking", providerId), turns.IngestAsync("it's smoking", providerId));

        Assert.Equal([IngestOutcome.Stored, IngestOutcome.Duplicate], outcomes.Order());
        Assert.True((await HazardAsync(turns)).NeedsAttention);
        await AssertOnceAsync(turns);
    }

    [Fact]
    public async Task A_model_that_never_answers_does_not_hold_back_a_delivery()
    {
        var deliverKind = $"deliver-{Guid.NewGuid():N}";
        await using var turns = await StartAsync(deliverKind: deliverKind);
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        turns.Model.Script = async (_, _) =>
        {
            called.TrySetResult();
            await release.Task; // ignores its cancellation, as a stuck call might
            return Say("ask-device");
        };
        await turns.ReceiveAsync("Hello");

        // The host's own loops, as in production, but taking only this test's kinds.
        var runner = await turns.Shop.InScopeAsync(s => Task.FromResult(ActivatorUtilities.CreateInstance<JobRunnerService>(s)));
        await runner.StartAsync(Ct);
        try
        {
            await called.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            var reply = await turns.QueueStaffReplyAsync("staff here", deliverKind);

            var status = "";
            for (var waited = 0; waited < 100 && status != "Sent"; waited++)
            {
                await Task.Delay(100, Ct);
                status = await turns.ReadAsync($"SELECT status FROM messages WHERE id = '{reply}'");
            }

            Assert.Equal("Sent", status);
            Assert.False(release.Task.IsCompleted);
            Assert.Equal(
                "Running", await turns.ReadAsync($"SELECT status FROM jobs WHERE kind = '{turns.Kind}'"));
        }
        finally
        {
            release.TrySetResult();
            await runner.StopAsync(CancellationToken.None);
            runner.Dispose();
        }
    }

    [Fact]
    public async Task Each_kind_of_job_runs_in_its_lane()
    {
        await using var shop = await BookingTests.StartAsync(fixture, configure: builder =>
        {
            builder.UseSetting(AssistantModule.ProviderKey, AssistantModule.FakeProvider);

            // Registrations only: this host must not take other tests' turns.
            builder.ConfigureTestServices(services => services.Remove(services.Single(
                d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(JobRunnerService))));
        });
        var registry = await shop.InScopeAsync(s => Task.FromResult(s.GetRequiredService<JobHandlerRegistry>()));

        Assert.Equal([TurnRunner.Kind], registry.KindsIn(JobLane.Assistant));
        Assert.Contains(DeliverReply.Kind, registry.KindsIn(JobLane.Delivery));
        Assert.Equal(registry.Kinds.Count, registry.KindsIn(JobLane.Delivery).Count + 1);
    }

    [Fact]
    public async Task A_message_whose_hazard_check_times_out_twice_goes_to_staff_once_without_the_model()
    {
        var hazards = new TimingOutHazardCheck();
        await using var turns = await StartAsync(hazards: hazards);
        turns.Model.Reply(Say("ask-device"));

        await turns.ReceiveAsync("Hello");
        Assert.Equal(1, hazards.Calls); // at ingestion, which leaves it to the turn's job
        Assert.Equal("Pending/0", await turns.ReadAsync($"SELECT status || '/' || attempts FROM jobs WHERE kind = '{turns.Kind}'"));

        await turns.RunAllAsync(); // and nothing is left to retry

        Assert.Equal(2, hazards.Calls);
        Assert.Equal(0, turns.Model.Calls);
        Assert.Equal("Succeeded/1", await turns.ReadAsync($"SELECT status || '/' || attempts FROM jobs WHERE kind = '{turns.Kind}'"));
        Assert.Equal("HandedOff/UncheckedHazard", await turns.OutcomesAsync(1));
        Assert.Equal([General], await turns.RepliesAsync()); // no hazard's text: its kind is unknown
        Assert.Equal("Staff/Handoff/true", await turns.HandlingAsync());
        Assert.True((await HazardAsync(turns)).NeedsAttention);
    }

    private static async Task AssertOnceAsync(Turns turns)
    {
        Assert.Equal("1/HandedOff/UrgentHazard", await turns.ReadAsync("SELECT count(*)::text FROM assistant_turns")
            + "/" + await turns.OutcomesAsync(1));
        Assert.Equal("1", await turns.ReadAsync("SELECT count(*)::text FROM messages WHERE direction = 'Inbound'"));
        Assert.Equal([Handoffs.UrgentText], await turns.RepliesAsync());
        Assert.Equal(DeliverReply.Kind, await turns.WarningJobsAsync());
        Assert.Equal("0", await turns.ReadAsync($"SELECT count(*)::text FROM jobs WHERE kind IN ('{turns.Kind}', '{TurnRunner.Kind}')"));
        Assert.Equal(0, turns.Model.Calls);
    }

    // --- Races ---

    [Theory]
    [InlineData("message")]
    [InlineData("staff")]
    [InlineData("staff,resume")]
    [InlineData("STOP")]
    [InlineData("STOP,START")]
    [InlineData("off")]
    [InlineData("off,on")]
    public async Task What_happens_during_the_model_call_drops_the_turn(string events)
    {
        await using var turns = await StartAsync();
        turns.Model.Script = async (request, call) =>
        {
            if (request.Results.Count == 0)
            {
                return Call("record_intake", ("field", "Device"), ("value", "Phone"));
            }

            foreach (var step in call > 2 ? [] : events.Split(','))
            {
                await turns.DoAsync(step);
            }

            return Say("ask-device");
        };
        await turns.ReceiveAsync("Hello");
        await turns.RunOneAsync();

        Assert.Equal(2, turns.Model.Calls);
        Assert.Equal("Discarded", await turns.OutcomesAsync(1));
        Assert.Empty(await turns.RepliesAsync());
        Assert.Equal("0", await turns.ReadAsync("SELECT count(*)::text FROM intake_revisions"));

        if (events == "message")
        {
            await turns.RunAllAsync();
            Assert.Single(await turns.RepliesAsync()); // the newer message's
        }
    }

    [Theory]
    [InlineData("staff,resume")]
    [InlineData("STOP,START")]
    [InlineData("off,on")]
    public async Task A_turn_from_an_earlier_state_does_not_start(string events)
    {
        await using var turns = await StartAsync();
        turns.Model.Reply(Say("ask-device"));
        await turns.ReceiveAsync("Hello");
        foreach (var step in events.Split(','))
        {
            await turns.DoAsync(step);
        }

        await turns.RunAllAsync();

        Assert.Equal(0, turns.Model.Calls);
        Assert.Equal("Discarded", await turns.OutcomesAsync(1));
    }

    [Fact]
    public async Task A_lost_lease_writes_nothing_and_the_retry_answers_once()
    {
        await using var turns = await StartAsync();
        turns.Model.Script = async (_, call) =>
        {
            if (call == 1)
            {
                await turns.Shop.SqlAsync($"UPDATE jobs SET lease_token = gen_random_uuid() WHERE kind = '{turns.Kind}' AND status = 'Running'");
            }

            return Say("ask-device");
        };
        await turns.ReceiveAsync("Hello");
        await turns.RunOneAsync();
        Assert.Empty(await turns.RepliesAsync());

        await turns.Shop.SqlAsync($"UPDATE jobs SET lease_expires_at = clock_timestamp() - interval '1 second' WHERE kind = '{turns.Kind}'");
        await turns.RunAllAsync();
        Assert.Single(await turns.RepliesAsync());
        Assert.Equal("1", await turns.ReadAsync("SELECT count(*)::text FROM assistant_turns WHERE started_at IS NOT NULL"));
    }

    [Fact]
    public async Task A_message_stored_while_the_final_writes_wait_for_the_contact_drops_the_turn()
    {
        await using var turns = await StartAsync();
        var called = new TaskCompletionSource();
        var go = new TaskCompletionSource();
        turns.Model.Script = async (_, call) =>
        {
            if (call == 1)
            {
                called.SetResult();
                await go.Task;
            }

            return Say("ask-device");
        };
        await turns.ReceiveAsync("Hello");
        var running = turns.RunOneAsync();
        await called.Task;
        await using (var ingestion = await fixture.OpenTenantTransactionAsync(turns.Shop.TenantId, Ct))
        {
            await ingestion.ExecuteAsync($"SELECT 1 FROM customer_contacts WHERE address = '{Customer}' FOR UPDATE", Ct);
            go.SetResult();
            await fixture.WaitUntilBlockedByAsync(ingestion, running, Ct);
            await ingestion.ExecuteAsync(
                """
                INSERT INTO messages (id, tenant_id, conversation_id, channel, direction, provider_message_id, text, received_at)
                SELECT gen_random_uuid(), tenant_id, id, 'Simulated', 'Inbound', 'newer', 'newer', now() FROM conversations
                WHERE contact_id = (SELECT id FROM customer_contacts WHERE address = '+15550100');
                INSERT INTO assistant_turns (tenant_id, message_id, conversation_id, handling_period, consent_sequence, settings_version, created_at)
                SELECT tenant_id, id, conversation_id, 0, 0, 1, now() FROM messages WHERE provider_message_id = 'newer'
                """, Ct);
            await ingestion.ExecuteAsync("COMMIT", Ct);
        }

        await running;
        Assert.Empty(await turns.RepliesAsync());
        Assert.Equal("Discarded", await turns.OutcomesAsync(1));
    }

    // --- Limits and failures ---

    [Fact]
    public async Task Retries_count_once_and_the_last_failure_calls_staff()
    {
        await using var turns = await StartAsync();
        turns.Model.Script = (_, _) => throw new InvalidOperationException("no model");
        await turns.ReceiveAsync("Hello");
        for (var attempt = 0; attempt <= JobPolicy.MaxAttempts; attempt++)
        {
            await turns.Shop.SqlAsync($"UPDATE jobs SET available_at = clock_timestamp() WHERE kind = '{turns.Kind}'");
            await turns.RunOneAsync();
        }

        Assert.Equal(JobPolicy.MaxAttempts, turns.Model.Calls);
        Assert.Equal("1", await turns.ReadAsync("SELECT count(*)::text FROM assistant_turns WHERE started_at IS NOT NULL"));
        Assert.Equal("HandedOff/Failed", await turns.OutcomesAsync(1));
        Assert.Equal([General], await turns.RepliesAsync());
        Assert.Equal("Staff/Handoff/true", await turns.HandlingAsync());
    }

    [Fact]
    public async Task Eight_rounds_without_a_reply_hand_off()
    {
        await using var turns = await StartAsync();
        turns.Model.Script = (_, _) => Task.FromResult(Call("list_services"));
        await turns.ReceiveAsync("Hello");
        await turns.RunAllAsync();

        Assert.Equal(new TurnLimits().MaxInvocations, turns.Model.Calls);
        Assert.Equal("HandedOff/Limit", await turns.OutcomesAsync(1));
    }

    [Fact]
    public async Task The_twenty_first_turn_hands_off_and_only_a_real_resume_starts_again()
    {
        await using var turns = await StartAsync();
        turns.Model.Reply(Say("ask-device"));
        for (var i = 1; i <= AssistantTurn.MaxPerPeriod; i++)
        {
            if (i == 10)
            {
                await turns.DoAsync("resume"); // already the assistant's: changes nothing
            }

            await turns.ReceiveAsync($"message {i}");
            await turns.RunAllAsync();
        }

        Assert.Equal(AssistantTurn.MaxPerPeriod, turns.Model.Calls);
        await turns.ReceiveAsync("one more");
        await turns.RunAllAsync();
        Assert.Equal(AssistantTurn.MaxPerPeriod, turns.Model.Calls);
        Assert.Equal("HandedOff/Limit", await turns.OutcomesAsync(21));

        await turns.DoAsync("resume");
        await turns.DoAsync("resume");
        Assert.Equal("1", await turns.ReadAsync($"SELECT max(handling_period)::text FROM conversations"));
        await turns.ReceiveAsync("again");
        await turns.RunAllAsync();
        Assert.Equal(AssistantTurn.MaxPerPeriod + 1, turns.Model.Calls);
    }

    [Fact]
    public async Task A_model_that_gives_up_leaves_its_notes_but_no_request()
    {
        await using var turns = await StartAsync();
        var service = await turns.Shop.AddServiceAsync(60);
        turns.Model.Script = (request, _) => Task.FromResult(request.Results.Count switch
        {
            0 => Call("find_times", ("serviceId", $"{service}")),
            1 => Call("request_time", ("serviceId", $"{service}"), ("offerId", OfferIds(request)[0])),
            2 => Call("record_intake", ("field", "Device"), ("value", "Phone")),
            _ => new AssistantModelOutput.HandOff(),
        });
        await turns.ReceiveAsync("A person please");
        await turns.RunAllAsync();

        Assert.Equal("0/0", await turns.BookedAsync());
        Assert.Equal("1", await turns.ReadAsync("SELECT count(*)::text FROM intake_revisions"));
        Assert.Equal([General], await turns.RepliesAsync());
    }

    [Fact]
    public async Task STOP_before_delivery_blocks_the_assistants_reply()
    {
        await using var turns = await StartAsync();
        turns.Model.Reply(Say("ask-device"));
        await turns.ReceiveAsync("Hello");

        // Holds back the delivery, which any host's runner may take.
        await turns.Shop.SqlAsync($"""
            INSERT INTO jobs (id, tenant_id, kind, subject_id, ordering_key, status, attempts, created_at, available_at)
            SELECT gen_random_uuid(), tenant_id, 'held-{turns.Kind}', gen_random_uuid(), id, 'Pending', 0, now(), now() FROM conversations
            WHERE contact_id = (SELECT id FROM customer_contacts WHERE address = '{Customer}')
            """);
        await turns.RunAllAsync();
        Assert.Single(await turns.RepliesAsync());
        await turns.DoAsync("STOP");
        await turns.Shop.SqlAsync($"DELETE FROM jobs WHERE kind = 'held-{turns.Kind}'");

        var status = "Queued";
        for (var i = 0; i < 100 && status == "Queued"; i++)
        {
            await Task.Delay(100, Ct);
            status = await turns.ReadAsync("SELECT status FROM messages WHERE origin = 'Assistant'");
        }

        Assert.Equal("Blocked", status);
    }

    // --- The switch ---

    [Fact]
    public async Task The_switch_is_off_at_first_and_only_the_owners()
    {
        await using var turns = await StartAsync(on: false);
        await turns.ReceiveAsync("it's smoking");
        Assert.Equal("0", await turns.ReadAsync("SELECT count(*)::text FROM assistant_turns"));

        using var owner = await turns.Shop.SignInAsync();
        using var staff = await turns.Shop.SignInAsync(await turns.Shop.Account.AddStaffAsync(fixture.Api.Services));
        Assert.Equal(
            new AssistantSettingsResponse(false, true),
            await staff.Http.GetFromJsonAsync<AssistantSettingsResponse>("/api/shop/assistant", Ct));
        using var refused = await staff.Http.PutAsJsonAsync("/api/shop/assistant", new UpdateAssistantSettingsRequest(true), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        foreach (var enabled in new[] { true, true, false, true })
        {
            using var saved = await owner.Http.PutAsJsonAsync("/api/shop/assistant", new UpdateAssistantSettingsRequest(enabled), Ct);
            Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        }

        Assert.Equal("true/3", await turns.ReadAsync("SELECT enabled || '/' || version FROM assistant_settings"));
        await turns.ReceiveAsync("Hello");
        await turns.ReceiveAsync("START");
        Assert.Equal("1", await turns.ReadAsync("SELECT count(*)::text FROM assistant_turns"));

        await using var other = await StartAsync(on: false);
        Assert.Equal("0", await other.ReadAsync("SELECT count(*)::text FROM assistant_settings"));
        Assert.Equal("0", await other.ReadAsync("SELECT count(*)::text FROM assistant_turns"));
    }

    // --- The demonstration ---

    [Fact]
    public async Task The_demonstration_goes_from_the_device_to_a_request_that_staff_see()
    {
        await using var turns = await StartAsync();
        await turns.Shop.AddServiceAsync(60, 10, 10); // the same times as the one that is chosen
        var service = await turns.Shop.AddServiceAsync(60, 50, 90);
        await turns.Shop.SqlAsync($"UPDATE services SET name = 'Deep clean' WHERE id = '{service}'");
        turns.Model.Script = (request, _) => Task.FromResult(DemoScript.Next(request));
        foreach (var text in new[] { "Hello", "A Pixel phone", "It is slow", "No", "Deep clean please", "2" })
        {
            await turns.ReceiveAsync(text);
            await turns.RunAllAsync();
        }

        string[] parts =
        [
            "Which device is it?", "What is the problem", "safe first steps", "lists these services",
            "nothing is reserved yet", "waiting for their decision",
        ];
        Assert.Equal(parts, (await turns.RepliesAsync()).Zip(parts, (reply, part) =>
            reply.Contains(part, StringComparison.Ordinal) ? part : reply));
        Assert.Equal($"{service}/1", await turns.ReadAsync("SELECT max(service_id::text) || '/' || count(*) FROM appointment_proposals"));
        Assert.Equal(
            "Device=A Pixel phone,Symptoms=It is slow",
            await turns.ReadAsync("SELECT string_agg(field || '=' || value, ',' ORDER BY sequence) FROM intake_revisions"));

        await turns.ReceiveAsync("What else?");
        await turns.RunAllAsync();
        Assert.Equal("Staff/Handoff/true", await turns.HandlingAsync());

        await turns.DoAsync("resume");
        await turns.ReceiveAsync("Hello again");
        await turns.RunAllAsync();
        Assert.StartsWith("Which device is it?", (await turns.RepliesAsync())[^1], StringComparison.Ordinal);
    }

    // --- What staff see ---

    [Fact]
    public async Task A_hazard_needs_attention_until_staff_deal_with_it_and_stays_visible()
    {
        await using var turns = await StartAsync();
        await turns.ReceiveAsync("it's smoking");
        var (reported, needsAttention) = await HazardAsync(turns); // at once, with no job run
        Assert.NotNull(reported);
        Assert.True(needsAttention);

        await turns.DoAsync("staff");
        Assert.Equal((reported, false), await HazardAsync(turns));
        await turns.DoAsync("resume");
        Assert.Equal((reported, false), await HazardAsync(turns));

        // A handoff for another reason needs attention, but not for the old hazard.
        turns.Model.Reply(new AssistantModelOutput.HandOff());
        await turns.ReceiveAsync("A person please");
        await turns.RunAllAsync();
        Assert.Equal("Staff/Handoff/true", await turns.HandlingAsync());
        Assert.Equal((reported, false), await HazardAsync(turns));

        // A later one, with staff already handling it, needs attention again until it is resumed.
        await turns.ReceiveAsync("it's smoking");
        await turns.RunAllAsync();
        Assert.True((await HazardAsync(turns)).NeedsAttention);
        await turns.DoAsync("resume");
        Assert.False((await HazardAsync(turns)).NeedsAttention);
    }

    private static async Task<(DateTimeOffset? ReportedAt, bool NeedsAttention)> HazardAsync(Turns turns)
    {
        using var client = await turns.Shop.SignInAsync();
        var page = await client.Http.GetFromJsonAsync<ConversationPage>("/api/conversations", Ct);
        var summary = Assert.Single(page!.Items, c => c.ContactAddress == Customer);
        var messages = await client.Http.GetFromJsonAsync<MessagePage>($"/api/conversations/{summary.Id}/messages", Ct);
        Assert.Equal(summary.Handling, messages!.Handling);
        return (summary.Handling.HazardReportedAt, summary.Handling.HazardNeedsAttention);
    }

    // --- Helpers ---

    /// <summary>An ID that no other call has, as a model would give.</summary>
    private static string NextId() => $"call-{Interlocked.Increment(ref s_ids)}";

#pragma warning disable CA1859 // One type, so that a script can mix them.
    private static AssistantModelOutput Say(string template) => new AssistantModelOutput.Reply(new AssistantReply(template, []));

    private static AssistantModelOutput Call(string name, params (string Name, string Value)[] arguments) =>
        new AssistantModelOutput.CallTools([new ToolCall(NextId(), name, arguments.ToDictionary(a => a.Name, a => a.Value))]);

    private static AssistantModelOutput Present(Guid service, string offer) => new AssistantModelOutput.Reply(new AssistantReply(
        "offer-times",
        [new(ReferenceKind.Service, $"{service}"), new(ReferenceKind.Estimate, $"{service}"), new(ReferenceKind.Slot, offer)]));

    private static AssistantModelOutput Awaiting(Guid service, string offer) => new AssistantModelOutput.Reply(new AssistantReply(
        "awaiting-staff", [new(ReferenceKind.Service, $"{service}"), new(ReferenceKind.PendingRequest, offer)]));

#pragma warning restore CA1859
    private static string[] OfferIds(AssistantModelRequest request)
    {
        using var json = System.Text.Json.JsonDocument.Parse(request.Results[0].Json);
        return [.. json.RootElement.EnumerateArray().Select(o => o.GetProperty("offerId").GetString()!)];
    }

    /// <param name="on">Whether the shop's switch is turned on.</param>
    /// <param name="deliverKind">If given, this test's own runner also delivers jobs of this kind, in the delivery lane.</param>
    /// <param name="hazards">Replaces the hazard check, at ingestion and in the turn's job.</param>
    /// <param name="limits">Replaces the turn's limits.</param>
    /// <param name="time">Replaces the host's clock (not the scheduling clock).</param>
    /// <param name="usage">Replaces the limits on model use.</param>
    /// <param name="provider">The Anthropic adapter over a stub handler, instead of the scripted model.</param>
    private async Task<Turns> StartAsync(
        bool on = true,
        string? deliverKind = null,
        IHazardCheck? hazards = null,
        TurnLimits? limits = null,
        TimeProvider? time = null,
        UsageOptions? usage = null,
        ProviderStub? provider = null)
    {
        var kind = $"turn-{Guid.NewGuid():N}";
        var model = new ScriptedModel();
        var shop = await BookingTests.StartAsync(fixture, configure: builder =>
        {
            if (provider is null)
            {
                builder.UseSetting(AssistantModule.ProviderKey, AssistantModule.FakeProvider);
            }
            else
            {
                builder.UseSetting(AssistantModule.ProviderKey, AssistantModule.AnthropicProvider);
                foreach (var (key, value) in provider.Settings)
                {
                    builder.UseSetting($"{AnthropicOptions.SectionName}:{key}", value);
                }
            }

            builder.ConfigureTestServices(services =>
            {
                if (provider is null)
                {
                    services.AddScoped<IAssistantModel>(sp =>
                    {
                        model.OpenTransaction = () => sp.GetRequiredService<AppDbContext>().Database.CurrentTransaction;
                        return model;
                    });
                }
                else
                {
                    services.Replace(ServiceDescriptor.Singleton(new AnthropicHandler(provider)));
                }

                // Only this test runs its turns, and nothing else.
                services.Remove(services.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(JobRunnerService)));
                services.RemoveAll<JobHandlerRegistration>();
                services.AddSingleton(new JobHandlerRegistration(kind, typeof(TurnRunner), JobLane.Assistant));
                if (deliverKind is not null)
                {
                    services.AddJobHandler<DeliverReply>(deliverKind);
                }

                if (hazards is not null)
                {
                    services.Replace(ServiceDescriptor.Singleton(hazards));
                }

                if (limits is not null)
                {
                    services.Replace(ServiceDescriptor.Singleton(limits));
                }

                if (time is not null)
                {
                    services.Replace(ServiceDescriptor.Singleton(time));
                }

                if (usage is not null)
                {
                    services.Replace(ServiceDescriptor.Singleton(Microsoft.Extensions.Options.Options.Create(usage)));
                }
            });
        });
        var turns = new Turns(fixture, shop, model, kind);
        if (on)
        {
            await turns.DoAsync("on");
        }

        return turns;
    }

    /// <summary>The real clock, moved by the test. Timers still run in real time.</summary>
    private sealed class ShiftedClock : TimeProvider
    {
        public TimeSpan Offset { get; set; }

        public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Offset;
    }

    private sealed class TimingOutHazardCheck : IHazardCheck
    {
        private int _calls;

        public int Calls => _calls;

        public Handoff? BeforeModel(string? customerText)
        {
            Interlocked.Increment(ref _calls);
            throw new System.Text.RegularExpressions.RegexMatchTimeoutException();
        }
    }

    private sealed class ScriptedModel : IAssistantModel
    {
        private int _calls;

        public int Calls => _calls;

        public Func<object?> OpenTransaction { get; set; } = () => null;

        /// <summary>Given the request and the number of the call.</summary>
        public Func<AssistantModelRequest, int, Task<AssistantModelOutput>> Script { get; set; } =
            (_, _) => throw new InvalidOperationException("The model must not be called.");

        public void Reply(AssistantModelOutput output) => Script = (_, _) => Task.FromResult(output);

        /// <summary>Zero unless a test sets a price.</summary>
        public FakeAccounting Accounting { get; } = new();

        /// <summary>What the answer used; the fake's own accounting unless a test says otherwise.</summary>
        public Func<AssistantModelRequest, AssistantModelOutput, ModelUsageReport> Usage { get; set; } = FakeAccounting.Usage;

        public ModelIdentity Identity => FakeAccounting.Identity;

        public ModelBound Bound(AssistantModelRequest request) => Accounting.Bound(request);

        public async Task<ModelAnswer> NextAsync(AssistantModelRequest request, CancellationToken cancellationToken)
        {
            var output = await Script(request, Interlocked.Increment(ref _calls));
            return new ModelAnswer(output, Usage(request, output));
        }
    }

    private sealed class Turns(IntegrationFixture fixture, BookingShop shop, ScriptedModel model, string kind) : IAsyncDisposable
    {
        private const string TheConversation = "(SELECT id FROM conversations WHERE contact_id = (SELECT id FROM customer_contacts WHERE address = '" + Customer + "'))";

        public BookingShop Shop => shop;

        public ScriptedModel Model => model;

        public string Kind => kind;

        public async Task ReceiveAsync(string text)
        {
            Assert.Equal(IngestOutcome.Stored, await IngestAsync(text, $"{Guid.NewGuid()}"));
            await TakeTurnJobsAsync();
        }

        /// <summary>Without asserting the outcome, and without taking the turn jobs.</summary>
        public async Task<IngestOutcome> IngestAsync(string text, string providerId) =>
            (await shop.InScopeAsync(s => s.GetRequiredService<IngestInboundMessage>().HandleAsync(
                new InboundMessage(ChannelType.Simulated, providerId, Customer, $"sim-{shop.TenantId}", text, DateTimeOffset.UtcNow, []),
                Ct))).Outcome;

        /// <summary>So that only this test's runner takes them.</summary>
        public Task TakeTurnJobsAsync() =>
            shop.SqlAsync($"UPDATE jobs SET kind = '{kind}' WHERE tenant_id = '{shop.TenantId}' AND kind = '{TurnRunner.Kind}'");

        /// <summary>
        /// As if the hazard check at ingestion had run out of time: the message gets an ordinary turn, whose job is
        /// left to find the hazard.
        /// </summary>
        public async Task ReceiveUncheckedAsync(string text)
        {
            await ReceiveAsync("(not checked yet)");
            await shop.SqlAsync($"""
                UPDATE messages SET text = '{text.Replace("'", "''", StringComparison.Ordinal)}'
                WHERE id = (SELECT id FROM messages WHERE direction = 'Inbound' ORDER BY sequence DESC LIMIT 1)
                """);
        }

        /// <summary>As saving a reply does, but with a job of the given kind.</summary>
        public async Task<Guid> QueueStaffReplyAsync(string text, string deliverKind)
        {
            var id = Guid.NewGuid();
            var conversation = Guid.Parse(await ReadAsync($"SELECT {TheConversation}::text"));
            await shop.SqlAsync($"""
                INSERT INTO messages (id, tenant_id, conversation_id, channel, direction, origin, client_message_id, sender_user_id, status, text, received_at)
                VALUES ('{id}', '{shop.TenantId}', '{conversation}', 'Simulated', 'Outbound', 'Staff', gen_random_uuid(), gen_random_uuid(), 'Queued', '{text}', now())
                """);
            await shop.RunAsync(s => s.GetRequiredService<JobEnqueuer>().EnqueueAsync(deliverKind, id, conversation, TimeSpan.Zero, Ct));
            return id;
        }

        /// <summary>The assistant's messages that have a delivery job, of any status, by kind.</summary>
        public Task<string> WarningJobsAsync() => ReadAsync(
            """
            SELECT coalesce(string_agg(j.kind, ','), '') FROM jobs j JOIN messages m ON m.id = j.subject_id
            WHERE m.origin = 'Assistant'
            """);

        public Task<bool> RunOneAsync() => shop.InScopeAsync(s => s.GetRequiredService<JobRunner>().RunNextAsync(Ct));

        public async Task RunAllAsync()
        {
            while (await shop.InScopeAsync(s => s.GetRequiredService<JobRunner>().RunNextAsync(Ct)))
            {
            }

            Assert.Equal("0", await ReadAsync($"SELECT count(*)::text FROM jobs WHERE kind = '{kind}' AND status IN ('Pending', 'Running')"));
        }

        public async Task DoAsync(string step)
        {
            switch (step)
            {
                case "message" or "STOP" or "START":
                    await ReceiveAsync(step);
                    return;
                case "on" or "off":
                    using (var owner = await shop.SignInAsync())
                    {
                        using var saved = await owner.Http.PutAsJsonAsync("/api/shop/assistant", new UpdateAssistantSettingsRequest(step == "on"), Ct);
                        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
                    }

                    return;
                case "staff":
                    var conversation = Guid.Parse(await ReadAsync($"SELECT {TheConversation}::text"));
                    var (outcome, _) = await shop.RunAsync(s => s.GetRequiredService<SaveReply>().HandleAsync(
                        conversation, Guid.NewGuid(), "staff here", Guid.NewGuid(), Ct));
                    Assert.Equal(SaveReplyOutcome.Saved, outcome);
                    return;
                case "resume":
                    using (var owner = await shop.SignInAsync())
                    {
                        var id = await ReadAsync($"SELECT {TheConversation}::text");
                        using var resumed = await owner.Http.PostAsync($"/api/conversations/{id}/resume", null, Ct);
                        Assert.Equal(HttpStatusCode.NoContent, resumed.StatusCode);
                    }

                    return;
                default:
                    throw new ArgumentOutOfRangeException(nameof(step));
            }
        }

        public Task<string> ReadAsync(string sql) => fixture.ReadAsTenantAsync(shop.TenantId, sql, Ct);

        public Task<string[]> RepliesAsync() => shop.RunAsync(s => s.GetRequiredService<AppDbContext>().Set<Message>()
            .Where(m => m.Origin == MessageOrigin.Assistant).OrderBy(m => m.Sequence).Select(m => m.Text!).ToArrayAsync(Ct));

        public Task<string> HandlingAsync() => ReadAsync(
            $"SELECT handled_by || '/' || coalesce(handling_reason, '') || '/' || needs_attention FROM conversations WHERE id = {TheConversation}");

        /// <summary>Proposals and stored offers.</summary>
        public Task<string> BookedAsync() => ReadAsync(
            "SELECT (SELECT count(*) FROM appointment_proposals) || '/' || (SELECT count(*) FROM offered_slots)");

        /// <summary>Of the conversation's n-th turn.</summary>
        public Task<string> OutcomesAsync(int turn) => ReadAsync(
            $"SELECT outcome || coalesce('/' || handoff_reason, '') FROM assistant_turns ORDER BY sequence LIMIT 1 OFFSET {turn - 1}");

        public ValueTask DisposeAsync() => shop.DisposeAsync();
    }
}
