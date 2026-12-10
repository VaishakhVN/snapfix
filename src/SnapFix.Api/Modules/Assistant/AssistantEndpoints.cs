using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Assistant.Contracts;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Assistant.Model;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Identity.Contracts;

namespace SnapFix.Api.Modules.Assistant;

public static class AssistantEndpoints
{
    public static void MapAssistantEndpoints(this RouteGroupBuilder api)
    {
        var settings = api.MapGroup("/shop/assistant")
            .WithTags("Assistant")
            .RequireAuthorization()
            .RequireTenant()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        settings.MapGet("/", GetAssistantSettings).WithName("GetAssistantSettings");
        settings.MapPut("/", UpdateAssistantSettings)
            .WithName("UpdateAssistantSettings")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Configuration);
        settings.MapGet("/usage", GetAssistantUsage)
            .WithName("GetAssistantUsage")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration);

        var intake = api.MapGroup("/conversations/{id:guid}/intake")
            .WithTags("Assistant")
            .RequireAuthorization()
            .RequireTenant()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        intake.MapGet("/", GetIntake).WithName("GetIntake");
        intake.MapPut("/{field}", CorrectIntake).WithName("CorrectIntake").ClassifyWrite(WriteKind.Other);
    }

    /// <summary>
    /// Returns the shop's model tokens in the current UTC day and month (ADR 0009): its limits, what was used, what is still
    /// reserved by calls without a known outcome, and what is left. Nothing about other shops or the platform's spend.
    /// </summary>
    internal static async Task<Ok<AssistantUsageResponse>> GetAssistantUsage(
        AppDbContext db,
        IOptions<UsageOptions> options,
        TimeProvider time,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var limits = options.Value;
        var day = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var month = new DateOnly(day.Year, day.Month, 1);
        var counters = await db.Set<ModelUsageCounter>()
            .Where(c => (c.Period == UsagePeriod.Day && c.StartsOn == day) || (c.Period == UsagePeriod.Month && c.StartsOn == month))
            .ToListAsync(cancellationToken);
        var open = await db.Set<ModelInvocation>()
            .Where(i => i.Month == month && (i.SettledAt == null || i.Outcome == InvocationOutcome.Unresolved))
            .Select(i => new { i.Day, i.ChargedInputTokens, i.ChargedOutputTokens })
            .ToListAsync(cancellationToken);

        UsageWindowResponse Window(UsagePeriod period, DateOnly startsOn, long inputLimit, long outputLimit)
        {
            var counter = counters.SingleOrDefault(c => c.Period == period);
            var pending = open.Where(i => period == UsagePeriod.Month || i.Day == startsOn).ToList();
            return new UsageWindowResponse(
                startsOn,
                Allowance(inputLimit, counter?.InputTokens ?? 0, pending.Sum(i => i.ChargedInputTokens)),
                Allowance(outputLimit, counter?.OutputTokens ?? 0, pending.Sum(i => i.ChargedOutputTokens)),
                pending.Count);
        }

        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new AssistantUsageResponse(
            Window(UsagePeriod.Day, day, limits.DailyInputTokens, limits.DailyOutputTokens),
            Window(UsagePeriod.Month, month, limits.MonthlyInputTokens, limits.MonthlyOutputTokens)));
    }

    /// <summary>The counter holds every charge, open ones included at their full reservation.</summary>
    private static TokenAllowanceResponse Allowance(long limit, long charged, long outstanding) =>
        new(limit, charged - outstanding, outstanding, Math.Max(0, limit - charged));

    /// <summary>Returns what the customer reported, with staff corrections and everything recorded before.</summary>
    internal static async Task<Results<Ok<IntakeResponse>, ProblemHttpResult>> GetIntake(
        Guid id,
        IntakeLog log,
        IBookingConversations conversations,
        IStaffDirectory staff,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        if (!(await conversations.ReadContactsAsync([id], cancellationToken)).ContainsKey(id))
        {
            return NotFound("Conversation not found.");
        }

        var revisions = await log.ReadAsync(id, cancellationToken);
        var effective = EffectiveIntake.From(revisions);
        var emails = await staff.ReadEmailsAsync([.. revisions.Select(r => r.StaffUserId).OfType<Guid>().Distinct()], cancellationToken);

        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new IntakeResponse([.. Enum.GetValues<IntakeField>().Select(field =>
        {
            var active = effective.GetValueOrDefault(field);
            return new IntakeFieldResponse(
                field.ToString(),
                active?.Value,
                active?.Author.ToString(),
                active?.AssistantValue,
                active is { Author: IntakeAuthor.Assistant or IntakeAuthor.Customer },
                [.. revisions.Where(r => r.Field == field).Select(r => new IntakeRevisionResponse(
                    r.Value,
                    r.Author.ToString(),
                    r.StaffUserId is { } user ? emails.GetValueOrDefault(user) : null,
                    r.RecordedAt))]);
        })], revisions.Max(r => (long?)r.Sequence) ?? 0));
    }

    /// <summary>
    /// Records what staff know, beside everything recorded before. It holds from then on, also after an appointment is
    /// confirmed, which keeps its own snapshot. Repeating it changes nothing.
    /// </summary>
    internal static async Task<Results<NoContent, ValidationProblem, ProblemHttpResult>> CorrectIntake(
        Guid id,
        string field,
        CorrectIntakeRequest request,
        IntakeLog log,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        if (!Enum.GetNames<IntakeField>().Contains(field))
        {
            return NotFound("Field not found.");
        }

        var value = request.Value?.Trim();
        if (value is not null && !IntakeRevision.IsValid(value))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["value"] = [$"Enter 1 to {IntakeRevision.ValueMaxLength} characters."],
            });
        }

        var staffUserId = Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
        return await log.CorrectAsync(id, Enum.Parse<IntakeField>(field), value, staffUserId, cancellationToken)
            ? TypedResults.NoContent()
            : NotFound("Conversation not found.");
    }

    private static ProblemHttpResult NotFound(string title) =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: title);

    /// <summary>Returns the shop's assistant switch.</summary>
    internal static async Task<Ok<AssistantSettingsResponse>> GetAssistantSettings(
        AppDbContext db, IServiceProvider services, CancellationToken cancellationToken) =>
        TypedResults.Ok(new AssistantSettingsResponse(
            await db.Set<AssistantSettings>().AnyAsync(s => s.Enabled, cancellationToken),
            services.GetService<IAssistantModel>() is not null));

    /// <summary>Turns the shop's assistant on or off. Owner only. Repeating it changes nothing.</summary>
    internal static async Task<NoContent> UpdateAssistantSettings(
        UpdateAssistantSettingsRequest request, AppDbContext db, ITenantContext tenant, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO assistant_settings (tenant_id, enabled, version) VALUES ({tenantId}, {request.Enabled}, 1)
            ON CONFLICT (tenant_id) DO UPDATE SET enabled = excluded.enabled, version = assistant_settings.version + 1
            WHERE assistant_settings.enabled <> excluded.enabled
            """,
            cancellationToken);
        return TypedResults.NoContent();
    }
}
