using Microsoft.Extensions.DependencyInjection.Extensions;

namespace SnapFix.Api.Infrastructure.Jobs;

public static class JobsRegistration
{
    public static IServiceCollection AddJobs(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<JobOptions>()
            .Bind(configuration.GetSection(JobOptions.SectionName))
            .Validate(o => o.IsValid, "Jobs: PollInterval must be 100 ms to 1 min; RetentionInterval 1 min to 1 day; in each lane, HandlerTimeout 100 ms to 5 min and Lease at least twice HandlerTimeout and at most 15 min; Assistant:Slots 1 to 8.")
            .ValidateOnStart();
        services.AddSingleton<JobHandlerRegistry>();
        services.AddSingleton<JobRunner>();
        services.AddScoped<JobStore>();
        services.AddScoped<JobEnqueuer>();
        services.AddScoped<JobLease>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<JobRunnerHeartbeat>();
        services.AddScoped<JobOperations>();
        services.AddScoped<JobRetention>();
        services.AddHostedService<JobRunnerService>();
        services.AddHostedService<JobRetentionService>();
        return services;
    }

    /// <summary>
    /// Lets a module handle one kind of job, in the lane whose loops may claim it (ADR 0007). The module also says what an
    /// owner may do about a dead-lettered job of the kind, and what to call it (ADR 0020): by default, only mark it handled.
    /// </summary>
    public static IServiceCollection AddJobHandler<THandler>(
        this IServiceCollection services,
        string kind,
        JobLane lane = JobLane.Delivery,
        JobManualAction manualAction = JobManualAction.MarkHandled,
        string? label = null)
        where THandler : class, IJobHandler
    {
        services.AddScoped<THandler>();
        services.AddSingleton(new JobHandlerRegistration(kind, typeof(THandler), lane, manualAction, label));
        return services;
    }
}
