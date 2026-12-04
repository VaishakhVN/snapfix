using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Assistant.Contracts;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Assistant.Model;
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
    }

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
