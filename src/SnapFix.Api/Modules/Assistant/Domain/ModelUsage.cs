using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Assistant.Domain;

/// <summary>Where a token count came from (ADR 0009). Never mixed: each count says which it is.</summary>
public enum UsageSource
{
    /// <summary>Computed by SnapFix: a reservation's upper bound, or the fake's deterministic accounting.</summary>
    Estimated,

    /// <summary>Reported by the provider for this call.</summary>
    Reported,

    /// <summary>Nothing trustworthy is known, for example after a timeout. The full reservation stays charged.</summary>
    Unknown,
}

public enum InvocationOutcome
{
    Answered,
    Transient,
    Permanent,

    /// <summary>The call's own timeout.</summary>
    TimedOut,

    /// <summary>Shutdown, the handler's timeout or a lost lease.</summary>
    Cancelled,

    /// <summary>Its attempt ended without settling it. Charged in full; a late settlement may still resolve it.</summary>
    Unresolved,
}

public enum UsagePeriod
{
    Day,
    Month,
}

/// <summary>
/// One actual model call: a retry is another. Metadata only: no customer text, arguments, results, errors, provider blocks or
/// request fingerprint (ADR 0009). Its charge counts in the UTC day and month in which it was reserved.
/// </summary>
public sealed class ModelInvocation : ITenantOwned
{
    private ModelInvocation()
    {
    }

    public Guid TenantId { get; private set; }

    /// <summary>The invocation's identity, unique across job attempts and in-attempt retries.</summary>
    public Guid Id { get; private set; }

    /// <summary>The turn's message.</summary>
    public Guid MessageId { get; private set; }

    public Guid JobId { get; private set; }

    public int JobAttempt { get; private set; }

    /// <summary>The lease under which it was reserved. Recovery leaves it alone while that lease is live.</summary>
    public Guid LeaseToken { get; private set; }

    /// <summary>Its number in the attempt, from 1, retries included.</summary>
    public int Number { get; private set; }

    public string PromptVersion { get; private set; } = "";

    public string Provider { get; private set; } = "";

    public string Model { get; private set; } = "";

    public DateOnly Day { get; private set; }

    public DateOnly Month { get; private set; }

    public DateTimeOffset ReservedAt { get; private set; }

    public long ReservedInputTokens { get; private set; }

    public long ReservedOutputTokens { get; private set; }

    public long ReservedMicros { get; private set; }

    /// <summary>What the balances count: the reservation until settled, then the actual usage if known.</summary>
    public long ChargedInputTokens { get; private set; }

    public long ChargedOutputTokens { get; private set; }

    public long ChargedMicros { get; private set; }

    public long? InputTokens { get; private set; }

    public long? OutputTokens { get; private set; }

    public UsageSource? UsageSource { get; private set; }

    public DateTimeOffset? SettledAt { get; private set; }

    public int? LatencyMs { get; private set; }

    public InvocationOutcome? Outcome { get; private set; }

    /// <summary>Reply, CallTools or HandOff.</summary>
    public string? OutputKind { get; private set; }

    /// <summary>Known tool names and how often each was called, with unknown ones counted as <c>other</c>.</summary>
    public string? ToolCounts { get; private set; }

    /// <summary>Images the call included (ADR 0010). Never their content, names or IDs.</summary>
    public int ImageCount { get; private set; }

    /// <summary>The prepared bytes of those images together.</summary>
    public long ImageBytes { get; private set; }
}

/// <summary>A shop's tokens and spend in one UTC day or month: the sum of its invocations' charges.</summary>
public sealed class ModelUsageCounter : ITenantOwned
{
    private ModelUsageCounter()
    {
    }

    public Guid TenantId { get; private set; }

    public UsagePeriod Period { get; private set; }

    public DateOnly StartsOn { get; private set; }

    public long InputTokens { get; private set; }

    public long OutputTokens { get; private set; }

    public long Micros { get; private set; }
}

/// <summary>Every shop's spend in one UTC month, in millionths of a US dollar. A platform table: it has no tenant.</summary>
public sealed class PlatformModelSpend
{
    private PlatformModelSpend()
    {
    }

    public DateOnly Month { get; private set; }

    public long Micros { get; private set; }
}
