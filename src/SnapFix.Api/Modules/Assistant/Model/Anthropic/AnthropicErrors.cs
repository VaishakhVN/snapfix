using Sdk = global::Anthropic;

namespace SnapFix.Api.Modules.Assistant.Model.Anthropic;

/// <summary>
/// How a failed call is classified (ADR 0011). Only the classification leaves here: SDK exceptions can carry addresses,
/// headers and response bodies, so they are never logged, rethrown or kept as an inner exception.
/// </summary>
internal static class AnthropicErrors
{
    public readonly record struct Classification(ModelFailure Failure, int? Status);

    public static Classification Classify(Exception exception) => exception switch
    {
        // A spent provider budget does not come back within a turn, even when it arrives as a 429.
        Sdk.Exceptions.AnthropicApiException e when IsSpendLimit(e) => new(ModelFailure.Permanent, Status(e)),
        Sdk.Exceptions.AnthropicRateLimitException e => new(ModelFailure.Transient, Status(e)),
        Sdk.Exceptions.AnthropicOverloadedException e => new(ModelFailure.Transient, Status(e)),
        Sdk.Exceptions.AnthropicGatewayTimeoutException e => new(ModelFailure.Transient, Status(e)),
        Sdk.Exceptions.AnthropicRequestTimeoutException e => new(ModelFailure.Transient, Status(e)),
        Sdk.Exceptions.Anthropic5xxException e => new(ModelFailure.Transient, Status(e)),
        Sdk.Exceptions.Anthropic4xxException e => new(ModelFailure.Permanent, Status(e)),
        Sdk.Exceptions.AnthropicIOException or HttpRequestException or TimeoutException => new(ModelFailure.Transient, null),
        _ => new(ModelFailure.Permanent, null),
    };

    /// <summary>The exception the session sees: the classification and a fixed message, nothing from the provider.</summary>
    public static AssistantModelException Sanitize(Exception exception, ModelUsageReport? usage = null)
    {
        var (failure, status) = Classify(exception);
        var code = status is { } s ? $" (HTTP {s})" : "";
        return new AssistantModelException(
            failure,
            failure == ModelFailure.Transient ? $"The model call failed and may succeed later{code}." : $"The model call was refused{code}.",
            usage: usage);
    }

    private static bool IsSpendLimit(Sdk.Exceptions.AnthropicApiException exception) =>
        exception is Sdk.Models.AnthropicEnforcedSpendLimitReachedException
            or Sdk.Models.AnthropicContractSpendLimitReachedException
            or Sdk.Models.AnthropicLinkedOrganizationSpendLimitReachedException
        || (int)exception.StatusCode == 402;

    private static int Status(Sdk.Exceptions.AnthropicApiException exception) => (int)exception.StatusCode;
}
