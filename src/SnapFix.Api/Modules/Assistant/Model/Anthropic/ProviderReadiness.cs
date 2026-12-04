using Microsoft.Extensions.Options;

namespace SnapFix.Api.Modules.Assistant.Model.Anthropic;

public enum ReadinessState
{
    /// <summary>Live access is off: nothing was or will be asked.</summary>
    Off,

    Checking,

    Available,

    /// <summary>The check failed: see <see cref="ProviderStatus.Reason"/>. Checked again later.</summary>
    Unavailable,
}

/// <param name="State">Where the check stands.</param>
/// <param name="Reason">A fixed code (network, unknown-model, no-image-input, rejected), never the provider's text.</param>
/// <param name="MaxInputTokens">The verified model's maximum input.</param>
/// <param name="ImageInput">Whether the verified model takes images.</param>
public sealed record ProviderStatus(ReadinessState State, string? Reason = null, long? MaxInputTokens = null, bool ImageInput = false);

/// <summary>
/// Whether the configured model was verified (ADR 0011). It is checked in the background, so readiness of the API, the inbox,
/// delivery and hazard handling never wait for it; until it is verified the assistant hands every turn to staff.
/// </summary>
internal sealed class ProviderReadiness
{
    private ProviderStatus _status = new(ReadinessState.Checking);

    public ProviderStatus Current => Volatile.Read(ref _status);

    public void Set(ProviderStatus status) => Volatile.Write(ref _status, status);
}

/// <summary>Verifies the model in the background, and again after a failure, only while live access is on.</summary>
internal sealed class ProviderVerification(
    IOptions<AnthropicOptions> options,
    AnthropicTransport transport,
    ProviderReadiness readiness,
    TimeProvider time,
    ILogger<ProviderVerification> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.LiveAccess)
        {
            readiness.Set(new ProviderStatus(ReadinessState.Off));
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var status = await VerifyAsync(stoppingToken);
            readiness.Set(status);
            if (status.State == ReadinessState.Available)
            {
                logger.LogInformation("The configured model was verified");
                return;
            }

            // Only the fixed code: never the provider's text, a body or the key.
            logger.LogWarning("The configured model could not be verified ({Reason}); the assistant stays unavailable", status.Reason);
            await Task.Delay(settings.RecheckInterval, time, stoppingToken);
        }
    }

    /// <summary>One check: the exact model exists, and takes images if they may be sent.</summary>
    public async Task<ProviderStatus> VerifyAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(settings.HttpTimeout);
            var model = await transport.Client.Models.Retrieve(settings.Model, cancellationToken: timeout.Token);
            if (model.ID != settings.Model)
            {
                return new ProviderStatus(ReadinessState.Unavailable, "unknown-model");
            }

            var images = model.Capabilities?.ImageInput?.Supported ?? false;
            if (settings.SendImages && !images)
            {
                return new ProviderStatus(ReadinessState.Unavailable, "no-image-input");
            }

            return new ProviderStatus(ReadinessState.Available, null, model.MaxInputTokens, images);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            return new ProviderStatus(ReadinessState.Unavailable, AnthropicErrors.Classify(e) switch
            {
                { Status: 404 } => "unknown-model",
                { Failure: ModelFailure.Transient } => "network",
                _ => "rejected",
            });
        }
    }
}
