using SnapFix.Api.Modules.Inventory.Contracts;

namespace SnapFix.Api.Modules.Inventory;

public static class InventoryModule
{
    public static IServiceCollection AddInventoryModule(this IServiceCollection services)
    {
        services.AddScoped<InventoryCommands>();
        services.AddScoped<IStockLedger, StockLedger>();
        services.AddScoped<IWorkOrderParts, WorkOrderParts>();
        services.AddScoped<StockReconciliation>();
        return services;
    }
}
