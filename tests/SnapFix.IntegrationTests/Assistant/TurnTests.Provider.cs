using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using SnapFix.Api.Modules.Assistant;
using SnapFix.Api.Modules.Assistant.Model.Anthropic;

namespace SnapFix.IntegrationTests.Assistant;

/// <summary>
/// The Anthropic adapter (ADR 0011) in the real runner, over a stub HTTP handler with a dummy key and synthetic JSON. No
/// request here leaves the process.
/// </summary>
public sealed partial class TurnTests
{
    private const string TestModel = "test-model";

    [Fact]
    public async Task With_live_access_off_a_configured_provider_sends_nothing_and_staff_handle_the_turn()
    {
        var stub = new ProviderStub(live: false, (_, _) => throw new InvalidOperationException("Nothing may be sent."));
        await using var turns = await StartAsync(provider: stub);
        Assert.Equal(ReadinessState.Off, (await ReadinessAsync(turns, ReadinessState.Off)).State);

        await turns.ReceiveAsync("My screen is cracked");
        await turns.RunAllAsync();
        await turns.ReceiveAsync("it's smoking"); // the hazard is still handled at ingestion
        await turns.RunAllAsync();

        Assert.Equal(0, stub.Count); // no model lookup, no inference
        Assert.Equal(0, await turns.Shop.InScopeAsync(s => Task.FromResult(s.GetRequiredService<AnthropicTransport>().Gate.Refused))); // none even tried
        Assert.Equal("HandedOff/ProviderUnavailable", await turns.OutcomesAsync(1));
        Assert.Equal("HandedOff/UrgentHazard", await turns.OutcomesAsync(2));
        Assert.Equal(General, (await turns.RepliesAsync())[0]);
        Assert.Equal("", await turns.ReadAsync(Invocations)); // nothing reserved
    }

    [Fact]
    public async Task An_unavailable_provider_keeps_the_assistant_off_while_the_inbox_and_hazards_keep_working()
    {
        var stub = new ProviderStub(live: true, (_, _) => Task.FromResult(Json(HttpStatusCode.ServiceUnavailable, """{"type":"error","error":{"type":"api_error","message":"down"}}""")));
        await using var turns = await StartAsync(provider: stub);
        Assert.Equal("network", (await ReadinessAsync(turns, ReadinessState.Unavailable)).Reason);

        await turns.ReceiveAsync("My screen is cracked");
        await turns.RunAllAsync();
        await turns.ReceiveAsync("it's smoking");
        await turns.RunAllAsync();

        Assert.Equal("HandedOff/ProviderUnavailable", await turns.OutcomesAsync(1));
        Assert.Equal("HandedOff/UrgentHazard", await turns.OutcomesAsync(2));
        Assert.True((await HazardAsync(turns)).NeedsAttention); // the inbox shows it
        Assert.All(stub.Sent, s => Assert.Equal($"GET /v1/models/{TestModel}", s.Request));
        Assert.Equal("", await turns.ReadAsync(Invocations));
    }

    [Fact]
    public async Task Each_request_for_an_answer_follows_its_own_committed_reservation_a_retry_too()
    {
        Turns? turns = null;
        var stub = new ProviderStub(live: true, async (request, _) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return Json(HttpStatusCode.OK, ModelInfo(images: false));
            }

            // Read through a connection of its own: only a committed reservation is visible here.
            var open = await turns!.ReadAsync(Invocations);
            return open.EndsWith("1/open/-", StringComparison.Ordinal)
                ? Json((HttpStatusCode)529, """{"type":"error","error":{"type":"overloaded_error","message":"busy"}}""")
                : Json(HttpStatusCode.OK, Answer("ask-device"));
        });
        stub.Observe = request => request.Method == HttpMethod.Post ? turns!.ReadAsync(Invocations) : Task.FromResult("");
        turns = await StartAsync(
            limits: new TurnLimits { RetryDelay = TimeSpan.FromMilliseconds(1) },
            usage: new UsageOptions { PlatformMonthlyMicros = 1_000 }, // one micro per million tokens: a test ceiling only
            provider: stub);
        await using var disposing = turns;
        await ReadinessAsync(turns, ReadinessState.Available);

        await turns.ReceiveAsync("My screen is cracked");
        await turns.RunAllAsync();

        var posts = stub.Sent.Where(s => s.Request == "POST /v1/messages").ToArray();
        Assert.Equal(["1/open/-", "1/Transient/Unknown,2/open/-"], posts.Select(p => p.Observed));
        Assert.Equal("1/Transient/Unknown,2/Answered/Reported", await turns.ReadAsync(Invocations));
        Assert.Equal("Replied", await turns.OutcomesAsync(1));
        Assert.EndsWith("Which device is it? The make and model help.", Assert.Single(await turns.RepliesAsync()), StringComparison.Ordinal);
        Assert.Equal("true", await CountersMatchAsync(turns));
    }

    [Theory]
    [InlineData(false, 20_000)] // the owner has not accepted the context window as the bound
    [InlineData(true, 1_000_000)] // accepted, but one call could exceed the shop's default daily allowance
    public async Task Without_a_defensible_bound_no_inference_is_requested(bool boundByContextWindow, long maxInput)
    {
        var stub = new ProviderStub(live: true, (request, _) => Task.FromResult(request.Method == HttpMethod.Get
            ? Json(HttpStatusCode.OK, ModelInfo(images: false, maxInput))
            : throw new InvalidOperationException("No inference may be requested.")));
        stub.Settings["BoundInputByContextWindow"] = boundByContextWindow ? "true" : "false";
        await using var turns = await StartAsync(usage: new UsageOptions { PlatformMonthlyMicros = 1_000 }, provider: stub);
        await ReadinessAsync(turns, ReadinessState.Available);

        await turns.ReceiveAsync("My screen is cracked");
        await turns.RunAllAsync();

        Assert.Equal("HandedOff/Budget", await turns.OutcomesAsync(1));
        Assert.DoesNotContain(stub.Sent, s => s.Request == "POST /v1/messages");
        Assert.Equal("", await turns.ReadAsync(Invocations)); // denied: nothing reserved
    }

    [Fact]
    public async Task With_image_sending_off_a_photo_only_turn_goes_to_staff_and_no_photo_is_sent()
    {
        var stub = new ProviderStub(live: true, (request, _) => Task.FromResult(request.Method == HttpMethod.Get
            ? Json(HttpStatusCode.OK, ModelInfo(images: true))
            : Json(HttpStatusCode.OK, Answer("ask-device"))));
        await using var turns = await StartAsync(usage: new UsageOptions { PlatformMonthlyMicros = 1_000 }, provider: stub);
        await ReadinessAsync(turns, ReadinessState.Available);

        await ReceiveAsync(turns, "", 40);
        await turns.RunAllAsync();
        Assert.Equal("HandedOff/PhotosWithheld", await turns.OutcomesAsync(1));
        Assert.Equal([General], await turns.RepliesAsync());
        Assert.DoesNotContain(stub.Sent, s => s.Request == "POST /v1/messages");

        // With text, the turn goes ahead, told only that a photo exists: no image and no photo observation is offered.
        await turns.DoAsync("resume");
        await ReceiveAsync(turns, "It is the screen", 41);
        await turns.RunAllAsync();
        var body = Assert.Single(stub.Sent, s => s.Request == "POST /v1/messages").Body;
        Assert.Contains("Customer [1 photo(s)]: It is the screen", body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"image\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("PhotoObservation", body, StringComparison.Ordinal);
        Assert.Equal("0/0", await turns.ReadAsync(
            "SELECT image_count || '/' || image_bytes FROM model_invocations"));
    }

    private static async Task<ProviderStatus> ReadinessAsync(Turns turns, ReadinessState state)
    {
        var readiness = await turns.Shop.InScopeAsync(s => Task.FromResult(s.GetRequiredService<ProviderReadiness>()));
        for (var i = 0; i < 200 && readiness.Current.State != state; i++)
        {
            await Task.Delay(25, Ct);
        }

        Assert.Equal(state, readiness.Current.State);
        return readiness.Current;
    }

    private static string ModelInfo(bool images, long maxInput = 20_000) =>
        $$$"""
        {"type":"model","id":"{{{TestModel}}}","display_name":"Test","created_at":"2026-01-01T00:00:00Z",
         "max_input_tokens":{{{maxInput}}},"max_tokens":32000,"capabilities":{"image_input":{"supported":{{{(images ? "true" : "false")}}} } } }
        """;

    private static string Answer(string template) =>
        $$$"""
        {"id":"msg_1","type":"message","role":"assistant","model":"{{{TestModel}}}","stop_reason":"tool_use","stop_sequence":null,
         "content":[{"type":"tool_use","id":"toolu_1","name":"reply","input":{"template":"{{{template}}}","references":[]} }],
         "usage":{"input_tokens":900,"output_tokens":40}}
        """;

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    /// <summary>
    /// Below the adapter's live-access gate: what reached the network, and what the test saw at that moment. With a dummy
    /// key, a test model and prices of one micro per million tokens.
    /// </summary>
    private sealed class ProviderStub(bool live, Func<HttpRequestMessage, string?, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        private readonly List<(string Request, string? Body, string Observed)> _sent = [];

        public Dictionary<string, string> Settings { get; } = new()
        {
            ["LiveAccess"] = live ? "true" : "false",
            ["ApiKey"] = "dummy-key-not-a-secret",
            ["Model"] = TestModel,
            ["InputMicrosPerMillion"] = "1",
            ["OutputMicrosPerMillion"] = "1",
            ["SendImages"] = "false",
            ["BoundInputByContextWindow"] = "true",
            ["RecheckInterval"] = "00:10:00",
        };

        /// <summary>Read when a request arrives, before it is answered.</summary>
        public Func<HttpRequestMessage, Task<string>> Observe { get; set; } = _ => Task.FromResult("");

        public IReadOnlyList<(string Request, string? Body, string Observed)> Sent
        {
            get
            {
                lock (_sent)
                {
                    return [.. _sent];
                }
            }
        }

        public int Count => Sent.Count;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var observed = await Observe(request);
            lock (_sent)
            {
                _sent.Add(($"{request.Method} {request.RequestUri!.AbsolutePath}", body, observed));
            }

            return await respond(request, body);
        }
    }
}
