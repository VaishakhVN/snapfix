namespace SnapFix.Api.Modules.Inventory;

public static class InventoryModule
{
    public static IServiceCollection AddInventoryModule(this IServiceCollection services)
    {
        services.AddScoped<InventoryCommands>();
        return services;
    }
}
