namespace SnapFix.Api.Modules.WorkOrders;

public static class WorkOrdersModule
{
    public static IServiceCollection AddWorkOrdersModule(this IServiceCollection services)
    {
        services.AddScoped<CheckInAppointment>();
        services.AddScoped<WorkOrderCommands>();
        return services;
    }
}
