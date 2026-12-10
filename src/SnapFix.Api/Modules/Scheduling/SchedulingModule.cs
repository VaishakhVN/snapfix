using SnapFix.Api.Modules.Scheduling.Contracts;

namespace SnapFix.Api.Modules.Scheduling;

public static class SchedulingModule
{
    public static IServiceCollection AddSchedulingModule(this IServiceCollection services)
    {
        services.AddScoped<ShopCalendar>();
        services.AddScoped<SlotOffers>();
        services.AddScoped<ISlotFacts, SlotFacts>();
        services.AddScoped<ISlotDrafts, SlotDrafts>();
        services.AddScoped<ProposalLock>();
        services.AddScoped<ConfirmProposal>();
        services.AddScoped<RejectProposal>();
        services.AddScoped<CancelAppointment>();
        services.AddScoped<IAppointmentCheckIn, AppointmentCheckIn>();
        return services;
    }
}
