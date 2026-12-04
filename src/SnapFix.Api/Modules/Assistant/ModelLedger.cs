using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Assistant.Model;

namespace SnapFix.Api.Modules.Assistant;

/// <summary>The version of the prompt templates and tool definitions that a deployment sends. Never of a request.</summary>
public static class TurnProtocol
{
    public const string Version = "2026-12-04.3";
}

/// <summary>
/// Limits on model use (ADR 0009). Tokens are limited per shop, in each UTC day and month, whatever the price. Spend is limited
/// for the whole platform per UTC month. The ceiling is zero, so nothing that costs money can be reserved until an owner of
/// the platform sets one.
/// </summary>
internal sealed class UsageOptions
{
    public const string SectionName = "Assistant:Usage";

    public long DailyInputTokens { get; set; } = 200_000;

    public long DailyOutputTokens { get; set; } = 20_000;

    public long MonthlyInputTokens { get; set; } = 2_000_000;

    public long MonthlyOutputTokens { get; set; } = 200_000;

    /// <summary>Millionths of a US dollar, for every shop together. Zero: real spending is off.</summary>
    public long PlatformMonthlyMicros { get; set; }

    public bool IsValid =>
        DailyInputTokens >= 0 && DailyOutputTokens >= 0 && MonthlyInputTokens >= 0 && MonthlyOutputTokens >= 0
        && PlatformMonthlyMicros >= 0;
}

/// <summary>Who makes the calls: one attempt of one turn's job.</summary>
internal sealed record InvocationContext(Guid MessageId, Guid JobId, int JobAttempt, Guid LeaseToken, ModelIdentity Identity);

/// <summary>The images a call includes, for the audit: how many, and their prepared bytes together (ADR 0010).</summary>
internal sealed record InvocationImages(int Count, long Bytes)
{
    public static InvocationImages None { get; } = new(0, 0);

    public static InvocationImages Of(AssistantModelRequest request) =>
        new(request.Images.Count, request.Images.Sum(i => (long)i.Content.Length));
}

/// <summary>A reserved call. Its charge belongs to these UTC periods, whenever it ends.</summary>
internal sealed record Reservation(Guid Id, DateOnly Day, DateOnly Month, ModelBound Bound);

/// <summary>How a call ended. The usage, if known, replaces the reservation as its charge.</summary>
internal sealed record InvocationSettlement(
    InvocationOutcome Outcome, ModelUsageReport? Usage, string? OutputKind, string? ToolCounts, int LatencyMs);

/// <summary>Reserves before every call and settles after it, for one attempt (see <see cref="ModelLedger"/>).</summary>
internal interface IInvocationLedger
{
    /// <summary>Null if the call may not be made: then it is not, and nothing is charged.</summary>
    Task<Reservation?> ReserveAsync(int number, ModelBound bound, InvocationImages images, CancellationToken cancellationToken);

    Task SettleAsync(Reservation reservation, InvocationSettlement settlement, CancellationToken cancellationToken);
}

/// <summary>
/// The model ledger (ADR 0009). Each call is reserved, with its invocation row, in one short transaction before it is made,
/// and settled in another after it. Balances are counters equal to the sum of their invocations' charges, so a charge can
/// never count twice. Locks, always in this order: the shop's day, the shop's month, the platform's month, then invocations.
/// </summary>
internal sealed class ModelLedger(
    AppDbContext db, TenantUnitOfWork unitOfWork, ITenantContext tenant, IOptions<UsageOptions> options, TimeProvider time)
{
    private static readonly string[] KnownTools =
        ["list_services", "find_times", "offered_times", "troubleshooting", "record_intake", "request_time"];

    /// <summary>The tool names that are known, with how often each was called; anything else counts as <c>other</c>.</summary>
    public static string ToolCounts(IEnumerable<ToolCall> calls) => JsonSerializer.Serialize(
        calls.GroupBy(c => KnownTools.Contains(c.Name) ? c.Name : "other")
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count()));

    public IInvocationLedger For(InvocationContext context) => new Attempt(this, context);

    public async Task<Reservation?> ReserveAsync(
        InvocationContext context, int number, ModelBound bound, InvocationImages images, CancellationToken cancellationToken)
    {
        // An adapter that cannot bound its call is never allowed to make it.
        if (!bound.IsDefensible || bound.InputTokens < 0 || bound.OutputTokens < 0 || bound.Micros < 0)
        {
            return null;
        }

        var now = time.GetUtcNow();
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        var month = new DateOnly(day.Year, day.Month, 1);
        var limits = options.Value;
        await using var transaction = await unitOfWork.BeginAsync(cancellationToken);

        var (dayIn, dayOut, _) = await LockCounterAsync(UsagePeriod.Day, day, cancellationToken);
        var (monthIn, monthOut, _) = await LockCounterAsync(UsagePeriod.Month, month, cancellationToken);
        var platform = bound.Micros > 0 ? await LockPlatformAsync(month, cancellationToken) : 0;
        if (dayIn + bound.InputTokens > limits.DailyInputTokens
            || dayOut + bound.OutputTokens > limits.DailyOutputTokens
            || monthIn + bound.InputTokens > limits.MonthlyInputTokens
            || monthOut + bound.OutputTokens > limits.MonthlyOutputTokens
            || platform + bound.Micros > limits.PlatformMonthlyMicros)
        {
            return null; // rolled back: nothing recorded, nothing charged
        }

        await RecoverAsync(cancellationToken);
        await AddAsync(day, month, bound.InputTokens, bound.OutputTokens, bound.Micros, cancellationToken);

        var id = Guid.CreateVersion7();
        var tenantId = tenant.TenantId;
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO model_invocations (
                tenant_id, id, message_id, job_id, job_attempt, lease_token, number, prompt_version, provider, model,
                day, month, reserved_at, reserved_input_tokens, reserved_output_tokens, reserved_micros,
                charged_input_tokens, charged_output_tokens, charged_micros, image_count, image_bytes)
            VALUES (
                {tenantId}, {id}, {context.MessageId}, {context.JobId}, {context.JobAttempt}, {context.LeaseToken}, {number},
                {context.Identity.PromptVersion}, {context.Identity.Provider}, {context.Identity.Model},
                {day}, {month}, {now}, {bound.InputTokens}, {bound.OutputTokens}, {bound.Micros},
                {bound.InputTokens}, {bound.OutputTokens}, {bound.Micros}, {images.Count}, {images.Bytes})
            """,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new Reservation(id, day, month, bound);
    }

    /// <summary>
    /// Settles a call once. Known usage replaces the reservation as its charge, also when it is larger; unknown usage keeps
    /// the reservation. A row that is settled already is left alone, unless recovery marked it unresolved.
    /// </summary>
    public async Task SettleAsync(Reservation reservation, InvocationSettlement settlement, CancellationToken cancellationToken)
    {
        var bound = reservation.Bound;
        var known = settlement.Usage is { Source: not UsageSource.Unknown } usage ? usage : null;
        var (input, output) = known is null ? (bound.InputTokens, bound.OutputTokens) : (known.InputTokens, known.OutputTokens);
        var micros = known is null
            ? bound.Micros
            : ModelBound.Price(input, output, bound.InputMicrosPerMillion, bound.OutputMicrosPerMillion);

        var tenantId = tenant.TenantId;
        await using var transaction = await unitOfWork.BeginAsync(cancellationToken);
        await LockCounterAsync(UsagePeriod.Day, reservation.Day, cancellationToken);
        await LockCounterAsync(UsagePeriod.Month, reservation.Month, cancellationToken);
        if (bound.Micros > 0 || micros > 0)
        {
            await LockPlatformAsync(reservation.Month, cancellationToken);
        }

        var rows = await db.Database.SqlQuery<ChargeRow>(
            $"""
            SELECT charged_input_tokens AS input, charged_output_tokens AS output, charged_micros AS micros,
                   settled_at IS NOT NULL AND outcome <> 'Unresolved' AS is_final
            FROM model_invocations WHERE tenant_id = {tenantId} AND id = {reservation.Id}
            FOR UPDATE
            """).ToListAsync(cancellationToken);
        if (rows is not [{ IsFinal: false } old])
        {
            return; // settled before: settling again changes nothing
        }

        await AddAsync(
            reservation.Day, reservation.Month, input - old.Input, output - old.Output, micros - old.Micros, cancellationToken);
        var source = settlement.Usage?.Source ?? UsageSource.Unknown;
        var now = time.GetUtcNow();
        await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE model_invocations
            SET charged_input_tokens = {input}, charged_output_tokens = {output}, charged_micros = {micros},
                input_tokens = {known?.InputTokens}, output_tokens = {known?.OutputTokens}, usage_source = {source.ToString()},
                settled_at = {now}, latency_ms = {settlement.LatencyMs}, outcome = {settlement.Outcome.ToString()},
                output_kind = {settlement.OutputKind}, tool_counts = {settlement.ToolCounts}::jsonb
            WHERE tenant_id = {tenantId} AND id = {reservation.Id}
            """,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Marks the shop's open calls whose attempt is over (its lease is no longer live) as unresolved. Their full reservation
    /// stays charged, so this changes no balance and can run any number of times. A call whose lease is live may still
    /// settle, and is left alone; an unresolved one may still settle late. Needs a transaction.
    /// </summary>
    public Task<int> RecoverAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        return db.Database.ExecuteSqlAsync(
            $"""
            UPDATE model_invocations i
            SET settled_at = {now}, outcome = 'Unresolved', usage_source = 'Unknown'
            WHERE i.settled_at IS NULL
              AND NOT EXISTS (
                SELECT 1 FROM jobs j
                WHERE j.id = i.job_id AND j.tenant_id = i.tenant_id AND j.status = 'Running'
                  AND j.lease_token = i.lease_token AND j.lease_expires_at > clock_timestamp())
            """,
            cancellationToken);
    }

    private async Task<(long Input, long Output, long Micros)> LockCounterAsync(
        UsagePeriod period, DateOnly startsOn, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var name = period.ToString();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO model_usage_counters (tenant_id, period, starts_on, input_tokens, output_tokens, micros)
            VALUES ({tenantId}, {name}, {startsOn}, 0, 0, 0)
            ON CONFLICT DO NOTHING
            """,
            cancellationToken);
        var rows = await db.Database.SqlQuery<ChargeRow>(
            $"""
            SELECT input_tokens AS input, output_tokens AS output, micros, false AS is_final
            FROM model_usage_counters WHERE tenant_id = {tenantId} AND period = {name} AND starts_on = {startsOn}
            FOR UPDATE
            """).ToListAsync(cancellationToken); // not composed: the lock stays in the outermost query
        var row = rows.Single();
        return (row.Input, row.Output, row.Micros);
    }

    private async Task<long> LockPlatformAsync(DateOnly month, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO platform_model_spend (month, micros) VALUES ({month}, 0) ON CONFLICT DO NOTHING", cancellationToken);
        var rows = await db.Database.SqlQuery<long>(
            $"""SELECT micros AS "Value" FROM platform_model_spend WHERE month = {month} FOR UPDATE""")
            .ToListAsync(cancellationToken);
        return rows.Single();
    }

    /// <summary>Adds to the counters the caller has locked.</summary>
    private async Task AddAsync(
        DateOnly day, DateOnly month, long input, long output, long micros, CancellationToken cancellationToken)
    {
        var (dayName, monthName, tenantId) = (nameof(UsagePeriod.Day), nameof(UsagePeriod.Month), tenant.TenantId);
        await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE model_usage_counters
            SET input_tokens = input_tokens + {input}, output_tokens = output_tokens + {output}, micros = micros + {micros}
            WHERE tenant_id = {tenantId}
              AND ((period = {dayName} AND starts_on = {day}) OR (period = {monthName} AND starts_on = {month}))
            """,
            cancellationToken);
        if (micros != 0)
        {
            await db.Database.ExecuteSqlAsync(
                $"UPDATE platform_model_spend SET micros = micros + {micros} WHERE month = {month}", cancellationToken);
        }
    }

    /// <summary>Its columns are named in snake case, like every mapped column.</summary>
    private sealed record ChargeRow(long Input, long Output, long Micros, bool IsFinal);

    private sealed class Attempt(ModelLedger ledger, InvocationContext context) : IInvocationLedger
    {
        public Task<Reservation?> ReserveAsync(
            int number, ModelBound bound, InvocationImages images, CancellationToken cancellationToken) =>
            ledger.ReserveAsync(context, number, bound, images, cancellationToken);

        public Task SettleAsync(Reservation reservation, InvocationSettlement settlement, CancellationToken cancellationToken) =>
            ledger.SettleAsync(reservation, settlement, cancellationToken);
    }
}
