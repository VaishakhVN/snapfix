using Microsoft.Extensions.Options;
using Sdk = global::Anthropic;

namespace SnapFix.Api.Modules.Assistant.Model.Anthropic;

/// <summary>
/// The one way out to Anthropic (ADR 0011): an SDK client with retries off, over an HTTP handler that refuses every request
/// while live access is off. Tests give it a stub handler; nothing else sends anything.
/// </summary>
internal sealed class AnthropicTransport : IDisposable
{
    private readonly HttpClient _http;

    public AnthropicTransport(IOptions<AnthropicOptions> options, HttpMessageHandler handler)
    {
        var settings = options.Value;
        Gate = new LiveAccessGate(settings.LiveAccess) { InnerHandler = handler };
        _http = new HttpClient(Gate, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        Client = new Sdk.AnthropicClient
        {
            // Read only here. A placeholder keeps the SDK from looking elsewhere; with live access off nothing is sent.
            ApiKey = settings.LiveAccess ? settings.ApiKey! : "live-access-off",
            MaxRetries = 0, // the session owns retries and deadlines (ADR 0008)

            // Set here, so that no environment variable can send requests elsewhere or put their content in traces.
            BaseUrl = Sdk.Core.EnvironmentUrl.Production,
            OpenTelemetry = false,
            Timeout = settings.HttpTimeout,
            HttpClient = _http,
        };
    }

    public Sdk.AnthropicClient Client { get; }

    public LiveAccessGate Gate { get; }

    public void Dispose() => _http.Dispose();
}

/// <summary>The network below the gate: a socket handler, or a test's stub.</summary>
internal sealed record AnthropicHandler(HttpMessageHandler Handler);

/// <summary>Refuses every request unless live access is on: the last line, below the adapter's own checks.</summary>
internal sealed class LiveAccessGate(bool liveAccess) : DelegatingHandler
{
    private int _refused;

    /// <summary>Requests refused here, which never left the process.</summary>
    public int Refused => _refused;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!liveAccess)
        {
            Interlocked.Increment(ref _refused);
            throw new InvalidOperationException("External calls are off.");
        }

        return base.SendAsync(request, cancellationToken);
    }
}
