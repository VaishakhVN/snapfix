using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Assistant.Model;
using SnapFix.Api.Modules.Assistant.Model.Anthropic;

namespace SnapFix.UnitTests.Assistant;

/// <summary>
/// The Anthropic adapter (ADR 0011) against a stub HTTP handler: a dummy key, synthetic JSON, and nothing that leaves the
/// process. No test here reaches the network.
/// </summary>
public sealed class AnthropicModelTests
{
    private const string ModelId = "test-model";
    private const string DummyKey = "dummy-key-not-a-secret";
    private const string Secret = "provider-text-that-must-not-escape";

    private static readonly DateOnly Today = new(2026, 6, 1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- Live access ---

    [Fact]
    public async Task With_live_access_off_nothing_leaves_the_process_even_with_a_model_a_key_and_prices()
    {
        var stub = new StubHandler();
        var adapter = Adapter(stub, o => o.LiveAccess = false);

        await adapter.Verification.StartAsync(Ct);
        await adapter.Verification.ExecuteTask!;
        Assert.Equal(ReadinessState.Off, adapter.Readiness.Current.State);

        Assert.False(adapter.Model.IsAvailable);
        Assert.False(adapter.Model.AcceptsImages);
        Assert.False(adapter.Model.Bound(Request()).IsDefensible);
        var refused = await Assert.ThrowsAsync<AssistantModelException>(() => adapter.Model.NextAsync(Request(), Ct));
        Assert.Equal(ModelFailure.Permanent, refused.Failure);

        // Even if a model were marked verified, and code called the client directly, the gate below refuses.
        adapter.Readiness.Set(new ProviderStatus(ReadinessState.Available, MaxInputTokens: 10_000, ImageInput: true));
        Assert.False(adapter.Model.IsAvailable);
        await Assert.ThrowsAnyAsync<Exception>(() => adapter.Transport.Client.Models.Retrieve(ModelId, cancellationToken: Ct));

        Assert.Equal(0, stub.Count);
        Assert.Equal(1, adapter.Transport.Gate.Refused);
    }

    // --- Readiness ---

    [Fact]
    public async Task A_verified_model_makes_the_assistant_available()
    {
        var stub = new StubHandler(_ => Json(HttpStatusCode.OK, ModelJson(ModelId, maxInput: 200_000, images: true)));
        var adapter = Adapter(stub);

        var status = await adapter.Verification.VerifyAsync(Ct);
        adapter.Readiness.Set(status);

        Assert.Equal(new ProviderStatus(ReadinessState.Available, null, 200_000, true), status);
        Assert.True(adapter.Model.IsAvailable);
        Assert.True(adapter.Model.AcceptsImages);
        var request = Assert.Single(stub.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"/v1/models/{ModelId}", request.Path);
        Assert.Equal(DummyKey, request.ApiKey); // the configured key only, never one from the environment
        Assert.Equal("api.anthropic.com", request.Host); // the first-party API, whatever ANTHROPIC_BASE_URL says
    }

    public static TheoryData<int, string, bool, string> Unverified => new()
    {
        { 503, ModelJson(ModelId, 200_000, true), true, "network" },
        { 529, ModelJson(ModelId, 200_000, true), true, "network" },
        { 404, ErrorJson("not_found_error"), true, "unknown-model" },
        { 401, ErrorJson("authentication_error"), true, "rejected" },
        { 200, ModelJson("another-model", 200_000, true), true, "unknown-model" },
        { 200, ModelJson(ModelId, 200_000, false), true, "no-image-input" },
    };

    [Theory]
    [MemberData(nameof(Unverified))]
    public async Task An_unverified_model_keeps_the_assistant_unavailable(int status, string body, bool sendImages, string reason)
    {
        var adapter = Adapter(new StubHandler(_ => Json((HttpStatusCode)status, body)), o => o.SendImages = sendImages);

        var result = await adapter.Verification.VerifyAsync(Ct);
        adapter.Readiness.Set(result);

        Assert.Equal(new ProviderStatus(ReadinessState.Unavailable, reason), result);
        Assert.False(adapter.Model.IsAvailable);
        Assert.False(adapter.Model.Bound(Request()).IsDefensible);
        Assert.DoesNotContain(Secret, result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_network_failure_keeps_the_assistant_unavailable()
    {
        var adapter = Adapter(new StubHandler(_ => throw new HttpRequestException(Secret)));

        Assert.Equal(new ProviderStatus(ReadinessState.Unavailable, "network"), await adapter.Verification.VerifyAsync(Ct));
    }

    [Fact]
    public void A_model_without_image_input_is_available_for_text_while_images_are_not_sent()
    {
        var adapter = Adapter(new StubHandler(), o => o.SendImages = false);
        adapter.Readiness.Set(new ProviderStatus(ReadinessState.Available, MaxInputTokens: 10_000, ImageInput: false));

        Assert.True(adapter.Model.IsAvailable);
        Assert.False(adapter.Model.AcceptsImages);
    }

    // --- The bound ---

    [Fact]
    public void The_bound_is_the_verified_maximum_input_only_when_the_owner_allows_it_and_prices_are_set()
    {
        Assert.Equal(
            new ModelBound(10_000, 1024, 3_000_000, 15_000_000, IsDefensible: true),
            Verified(o => o.BoundInputByContextWindow = true).Bound(Request()));

        Assert.False(Verified(o => o.BoundInputByContextWindow = false).Bound(Request()).IsDefensible);
        Assert.False(Verified(o => o.InputMicrosPerMillion = null).Bound(Request()).IsDefensible);
        Assert.False(Verified(o => o.OutputMicrosPerMillion = 0).Bound(Request()).IsDefensible);
        Assert.False(Verified(o => o.SendImages = false).Bound(Request(images: 1)).IsDefensible);
    }

    [Theory]
    [InlineData(null, 1L)]
    [InlineData(0L, 1L)]
    [InlineData(1L, null)]
    [InlineData(1L, 0L)]
    public void Live_access_without_both_prices_is_invalid_configuration(long? input, long? output)
    {
        var options = Options(o => (o.InputMicrosPerMillion, o.OutputMicrosPerMillion) = (input, output));

        Assert.False(options.HasPrices);
        Assert.False(options.IsValid);
        options.LiveAccess = false;
        Assert.True(options.IsValid); // offline, a model ID is enough
    }

    [Fact]
    public void Live_access_needs_a_key()
    {
        Assert.False(Options(o => o.ApiKey = " ").IsValid);
        Assert.False(Options(o => o.Model = "").IsValid);
        Assert.True(Options().IsValid);
    }

    // --- The request ---

    [Fact]
    public async Task The_request_carries_the_transcript_rounds_and_tools_with_no_retries()
    {
        var stub = new StubHandler(_ => Json(HttpStatusCode.OK, MessageJson("end_turn", Reply("ask-device"))));
        var model = Verified(o => o.SendImages = false, stub);
        var call = new ToolCall("toolu_1", "list_services", new Dictionary<string, string>());
        var earlier = new AssistantModelOutput.CallTools([call]) { ProviderState = Echo("toolu_1") };
        var request = Request() with
        {
            Rounds = [new ModelRound([call], [new ToolResult(call, "[]")]) { ProviderState = earlier.ProviderState }],
        };

        Assert.IsType<AssistantModelOutput.Reply>((await model.NextAsync(request, Ct)).Output);

        var sent = Assert.Single(stub.Requests);
        Assert.Equal("/v1/messages", sent.Path);
        using var body = JsonDocument.Parse(sent.Body!);
        var root = body.RootElement;
        Assert.Equal(ModelId, root.GetProperty("model").GetString());
        Assert.Equal(1024, root.GetProperty("max_tokens").GetInt32());
        var messages = root.GetProperty("messages").EnumerateArray().ToArray();
        Assert.Equal(["user", "assistant", "user"], messages.Select(m => m.GetProperty("role").GetString()));
        Assert.Contains(messages[0].GetProperty("content").EnumerateArray(), b => b.GetProperty("text").GetString() == "Customer: My screen is cracked");
        Assert.Equal("toolu_1", messages[1].GetProperty("content")[0].GetProperty("id").GetString());
        Assert.Equal("toolu_1", messages[2].GetProperty("content")[0].GetProperty("tool_use_id").GetString());
        Assert.DoesNotContain("PhotoObservation", sent.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"image\"", sent.Body, StringComparison.Ordinal);
        Assert.Equal("0", sent.RetryCount ?? "0");
    }

    [Fact]
    public async Task Images_are_sent_only_when_allowed_and_then_offer_the_photo_observation()
    {
        var stub = new StubHandler(_ => Json(HttpStatusCode.OK, MessageJson("end_turn", Reply("ask-device"))));
        var model = Verified(configure: null, stub);

        await model.NextAsync(Request(images: 1), Ct);

        var body = Assert.Single(stub.Requests).Body!;
        Assert.Contains("PhotoObservation", body, StringComparison.Ordinal);
        Assert.Contains("\"media_type\":\"image/jpeg\"", body, StringComparison.Ordinal);
        Assert.Contains(Convert.ToBase64String([1, 2, 3]), body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Images_are_never_sent_while_image_sending_is_off()
    {
        var stub = new StubHandler();
        var model = Verified(o => o.SendImages = false, stub);

        var refused = await Assert.ThrowsAsync<AssistantModelException>(() => model.NextAsync(Request(images: 1), Ct));

        Assert.Equal(ModelFailure.Permanent, refused.Failure);
        Assert.Equal(0, stub.Count);
    }

    [Fact]
    public async Task A_round_from_another_model_is_not_sent()
    {
        var stub = new StubHandler();
        var call = new ToolCall("toolu_1", "list_services", new Dictionary<string, string>());
        var request = Request() with { Rounds = [new ModelRound([call], [new ToolResult(call, "[]")])] };

        await Assert.ThrowsAsync<AssistantModelException>(() => Verified(configure: null, stub).NextAsync(request, Ct));
        Assert.Equal(0, stub.Count);
    }

    // --- The answer ---

    [Fact]
    public async Task Information_tools_come_back_with_their_IDs_and_the_blocks_to_send_back()
    {
        var answer = await AnswerAsync(MessageJson(
            "tool_use",
            """{"type":"thinking","thinking":"t","signature":"sig"}""",
            """{"type":"tool_use","id":"toolu_a","name":"list_services","input":{}}""",
            """{"type":"tool_use","id":"toolu_b","name":"record_intake","input":{"field":"Device","value":"Phone"}}"""));

        var calls = Assert.IsType<AssistantModelOutput.CallTools>(answer.Output);
        Assert.Equal(["toolu_a", "toolu_b"], calls.Calls.Select(c => c.Id));
        Assert.Equal("Phone", calls.Calls[1].Arguments["value"]);
        Assert.Equal(3, Assert.IsType<List<Anthropic.Models.Messages.ContentBlockParam>>(calls.ProviderState).Count);
        Assert.Equal(new ModelUsageReport(10 + 3 + 2, 5, UsageSource.Reported), answer.Usage);
    }

    public static TheoryData<string, string> Rejections => new()
    {
        { "ambiguous", MessageJson("tool_use", Reply("ask-device"), """{"type":"tool_use","id":"toolu_b","name":"request_time","input":{"serviceId":"s","offerId":"o"}}""") },
        { "ambiguous", MessageJson("tool_use", Reply("ask-device"), """{"type":"tool_use","id":"toolu_b","name":"hand_off","input":{}}""") },
        { "no-tool", MessageJson("end_turn", """{"type":"text","text":"Your phone needs a new screen for $99."}""") },
        { "invalid-reply", MessageJson("tool_use", """{"type":"tool_use","id":"toolu_r","name":"reply","input":{"template":"ask-device"}}""") },
        { "invalid-reply", MessageJson("tool_use", """{"type":"tool_use","id":"toolu_r","name":"reply","input":{"template":"ask-device","references":[{"kind":"0","id":"x"}]}}""") },
        { "invalid-reply", MessageJson("tool_use", """{"type":"tool_use","id":"toolu_r","name":"reply","input":{"template":"ask-device","references":[],"text":"free text"}}""") },
        { "invalid-handoff", MessageJson("tool_use", """{"type":"tool_use","id":"toolu_h","name":"hand_off","input":{"note":"x"}}""") },
        { "invalid-arguments", MessageJson("tool_use", """{"type":"tool_use","id":"toolu_a","name":"find_times","input":{"serviceId":5}}""") },
    };

    [Theory]
    [MemberData(nameof(Rejections))]
    public async Task Anything_but_one_terminal_call_or_a_round_of_information_tools_is_rejected(string reason, string json)
    {
        var answer = await AnswerAsync(json);

        Assert.Equal(new AssistantModelOutput.Rejected(reason), answer.Output);
        Assert.Equal(UsageSource.Reported, answer.Usage.Source); // charged as reported
    }

    [Fact]
    public async Task A_reply_is_a_template_and_references()
    {
        var answer = await AnswerAsync(MessageJson(
            "tool_use",
            """{"type":"tool_use","id":"toolu_r","name":"reply","input":{"template":"offer-times","references":[{"kind":"Service","id":"s1"},{"kind":"Slot","id":"o1"}]}}"""));

        var reply = Assert.IsType<AssistantModelOutput.Reply>(answer.Output).Value;
        Assert.Equal("offer-times", reply.Template);
        Assert.Equal([new(ReferenceKind.Service, "s1"), new(ReferenceKind.Slot, "o1")], reply.References);
    }

    [Fact]
    public async Task A_refusal_or_a_lone_handoff_hands_the_turn_to_staff()
    {
        Assert.IsType<AssistantModelOutput.HandOff>((await AnswerAsync(MessageJson("refusal"))).Output);
        Assert.IsType<AssistantModelOutput.HandOff>((await AnswerAsync(MessageJson(
            "tool_use", """{"type":"tool_use","id":"toolu_h","name":"hand_off","input":{}}"""))).Output);
    }

    [Theory]
    [InlineData("Urgent", Hazard.Urgent)]
    [InlineData("Battery", Hazard.Battery)]
    [InlineData("Liquid", Hazard.Liquid)]
    public async Task A_handoff_may_name_a_hazard_the_model_saw(string name, Hazard hazard)
    {
        var answer = await AnswerAsync(MessageJson(
            "tool_use", $$$"""{"type":"tool_use","id":"toolu_h","name":"hand_off","input":{"hazard":"{{{name}}}"} }"""));

        Assert.Equal(new AssistantModelOutput.HandOff(hazard), answer.Output);
    }

    [Theory]
    [InlineData("""{"hazard":"Fire"}""")]
    [InlineData("""{"hazard":"0"}""")]
    [InlineData("""{"hazard":1}""")]
    [InlineData("""{"hazard":"Liquid","note":"x"}""")]
    public async Task A_handoff_with_anything_else_is_rejected(string input)
    {
        var answer = await AnswerAsync(MessageJson(
            "tool_use", $$$"""{"type":"tool_use","id":"toolu_h","name":"hand_off","input":{{{input}}} }"""));

        Assert.Equal(new AssistantModelOutput.Rejected("invalid-handoff"), answer.Output);
    }

    [Theory]
    [InlineData("max_tokens")]
    [InlineData("pause_turn")]
    [InlineData("model_context_window_exceeded")]
    public async Task A_cut_off_answer_fails_permanently_and_keeps_its_reported_usage(string stop)
    {
        var model = Verified(configure: null, new StubHandler(_ => Json(HttpStatusCode.OK, MessageJson(stop, Reply("ask-device")))));

        var failed = await Assert.ThrowsAsync<AssistantModelException>(() => model.NextAsync(Request(), Ct));

        Assert.Equal(ModelFailure.Permanent, failed.Failure);
        Assert.Equal(new ModelUsageReport(15, 5, UsageSource.Reported), failed.Usage);
    }

    // --- Failures ---

    public static TheoryData<int, string, ModelFailure> Failures => new()
    {
        { 429, ErrorJson("rate_limit_error"), ModelFailure.Transient },
        { 429, SpendLimitJson("enforced_spend_limit_reached"), ModelFailure.Permanent },
        { 429, SpendLimitJson("contract_spend_limit_reached"), ModelFailure.Permanent },
        { 400, SpendLimitJson("linked_organization_spend_limit_reached"), ModelFailure.Permanent },
        { 402, ErrorJson("billing_error"), ModelFailure.Permanent },
        { 529, ErrorJson("overloaded_error"), ModelFailure.Transient },
        { 500, ErrorJson("api_error"), ModelFailure.Transient },
        { 504, ErrorJson("timeout_error"), ModelFailure.Transient },
        { 408, ErrorJson("timeout_error"), ModelFailure.Transient },
        { 400, ErrorJson("invalid_request_error"), ModelFailure.Permanent },
        { 401, ErrorJson("authentication_error"), ModelFailure.Permanent },
        { 403, ErrorJson("permission_error"), ModelFailure.Permanent },
        { 404, ErrorJson("not_found_error"), ModelFailure.Permanent },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task A_failure_is_classified_once_and_carries_nothing_from_the_provider(int status, string body, ModelFailure failure)
    {
        var stub = new StubHandler(_ => Json((HttpStatusCode)status, body));
        var model = Verified(configure: null, stub);

        var failed = await Assert.ThrowsAsync<AssistantModelException>(() => model.NextAsync(Request(), Ct));

        Assert.Equal(failure, failed.Failure);
        Assert.Null(failed.InnerException);
        Assert.Null(failed.Usage); // nothing reported: the reservation stays charged
        Assert.DoesNotContain(Secret, failed.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(DummyKey, failed.ToString(), StringComparison.Ordinal);
        Assert.Contains($"HTTP {status}", failed.Message, StringComparison.Ordinal);
        Assert.Equal(1, stub.Count); // the SDK does not retry: the session does
    }

    [Fact]
    public async Task A_network_failure_is_transient_and_sanitized()
    {
        var model = Verified(configure: null, new StubHandler(_ => throw new HttpRequestException(Secret, new IOException(Secret))));

        var failed = await Assert.ThrowsAsync<AssistantModelException>(() => model.NextAsync(Request(), Ct));

        Assert.Equal(ModelFailure.Transient, failed.Failure);
        Assert.Null(failed.InnerException);
        Assert.DoesNotContain(Secret, failed.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_sessions_own_cancellation_is_not_a_failure()
    {
        using var cancelled = new CancellationTokenSource();
        var model = Verified(configure: null, new StubHandler(_ =>
        {
            cancelled.Cancel();
            throw new TaskCanceledException();
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => model.NextAsync(Request(), cancelled.Token));
    }

    // --- Helpers ---

    private static AnthropicOptions Options(Action<AnthropicOptions>? configure = null)
    {
        var options = new AnthropicOptions
        {
            LiveAccess = true,
            ApiKey = DummyKey,
            Model = ModelId,
            InputMicrosPerMillion = 3_000_000,
            OutputMicrosPerMillion = 15_000_000,
            SendImages = true,
            BoundInputByContextWindow = true,
        };
        configure?.Invoke(options);
        return options;
    }

    private sealed record Parts(AnthropicModel Model, AnthropicTransport Transport, ProviderReadiness Readiness, ProviderVerification Verification);

    private static Parts Adapter(StubHandler stub, Action<AnthropicOptions>? configure = null)
    {
        var options = Microsoft.Extensions.Options.Options.Create(Options(configure));
        var transport = new AnthropicTransport(options, stub);
        var readiness = new ProviderReadiness();
        return new Parts(
            new AnthropicModel(options, transport, readiness),
            transport,
            readiness,
            new ProviderVerification(options, transport, readiness, TimeProvider.System, NullLogger<ProviderVerification>.Instance));
    }

    /// <summary>As if the model had been verified, with a 10,000-token maximum input and image input.</summary>
    private static AnthropicModel Verified(Action<AnthropicOptions>? configure, StubHandler? stub = null)
    {
        var adapter = Adapter(stub ?? new StubHandler(), configure);
        adapter.Readiness.Set(new ProviderStatus(ReadinessState.Available, MaxInputTokens: 10_000, ImageInput: true));
        return adapter.Model;
    }

    private static Task<ModelAnswer> AnswerAsync(string json) =>
        Verified(configure: null, new StubHandler(_ => Json(HttpStatusCode.OK, json))).NextAsync(Request(), Ct);

    private static AssistantModelRequest Request(int images = 0) => new(
        [new AssistantMessage(AssistantRole.Customer, "My screen is cracked", images)],
        Today,
        [],
        [.. Enumerable.Range(0, images).Select(_ => new ModelImage(new byte[] { 1, 2, 3 }, "image/jpeg"))]);

    private static List<Anthropic.Models.Messages.ContentBlockParam> Echo(string id) =>
    [
        new Anthropic.Models.Messages.ToolUseBlockParam
        {
            ID = id,
            Name = "list_services",
            Input = new Dictionary<string, JsonElement>(),
        },
    ];

    private static string Reply(string template) =>
        $$$"""{"type":"tool_use","id":"toolu_r","name":"reply","input":{"template":"{{{template}}}","references":[]}}""";

    private static string MessageJson(string stop, params string[] blocks) =>
        $$$"""
        {"id":"msg_1","type":"message","role":"assistant","model":"{{{ModelId}}}","content":[{{{string.Join(",", blocks)}}}],
         "stop_reason":"{{{stop}}}","stop_sequence":null,
         "usage":{"input_tokens":10,"output_tokens":5,"cache_creation_input_tokens":3,"cache_read_input_tokens":2}}
        """;

    private static string ModelJson(string id, long maxInput, bool images) =>
        $$$"""
        {"type":"model","id":"{{{id}}}","display_name":"Test","created_at":"2026-01-01T00:00:00Z","max_input_tokens":{{{maxInput}}},
         "max_tokens":32000,"capabilities":{"image_input":{"supported":{{{(images ? "true" : "false")}}} } } }
        """;

    private static string ErrorJson(string type) =>
        $$$"""{"type":"error","error":{"type":"{{{type}}}","message":"{{{Secret}}}"},"request_id":"req_{{{Secret}}}"}""";

    private static string SpendLimitJson(string code) =>
        $$$"""{"type":"error","error":{"type":"rate_limit_error","message":"{{{Secret}}}","details":{"error_code":"{{{code}}}"} } }""";

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    internal sealed record Sent(HttpMethod Method, string Host, string Path, string? ApiKey, string? RetryCount, string? Body);

    /// <summary>Answers every request itself; by default, any request fails the test.</summary>
    internal sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage>? respond = null) : HttpMessageHandler
    {
        private readonly List<Sent> _requests = [];

        public IReadOnlyList<Sent> Requests
        {
            get
            {
                lock (_requests)
                {
                    return [.. _requests];
                }
            }
        }

        public int Count => Requests.Count;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (_requests)
            {
                _requests.Add(new Sent(
                    request.Method,
                    request.RequestUri!.Host,
                    request.RequestUri.AbsolutePath,
                    request.Headers.Authorization is { Scheme: "Bearer", Parameter: var key } ? key : null,
                    request.Headers.TryGetValues("x-stainless-retry-count", out var retries) ? retries.Single() : null,
                    body));
            }

            return (respond ?? (_ => throw new InvalidOperationException("No request was expected.")))(request);
        }
    }
}
