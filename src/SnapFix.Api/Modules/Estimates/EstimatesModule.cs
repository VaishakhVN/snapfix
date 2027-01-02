using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.Api.Modules.WorkOrders.Contracts;

namespace SnapFix.Api.Modules.Estimates;

public static class EstimatesModule
{
    public static IServiceCollection AddEstimatesModule(this IServiceCollection services)
    {
        services.AddOptions<EstimateOptions>().BindConfiguration(EstimateOptions.Section);
        services.AddScoped<EstimateCommands>();
        services.AddScoped<PricingTermsCommands>();
        services.AddScoped<IRepairAuthority, RepairAuthority>();
        services.AddScoped<IOpenEstimates, OpenEstimates>();
        services.AddScoped<ApprovalCommands>();
        services.AddScoped<IApprovalSessionCloser, ApprovalSessionCloser>();
        services.AddScoped<PartReservations>();
        services.AddScoped<PartUseCommands>();
        services.AddScoped<WorkOrderPartsView>();
        services.AddScoped<IPartDemands, PartDemands>();
        services.AddJobHandler<StockFillJob>(StockFill.Kind, manualAction: JobManualAction.Retry, label: "Stock fill");
        return services;
    }
}
