namespace SnapFix.Api.Infrastructure.Jobs;

public static class JobsRegistration
{
    public static IServiceCollection AddJobs(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<JobOptions>()
            .Bind(configuration.GetSection(JobOptions.SectionName))
            .Validate(o => o.IsValid, "Jobs: PollInterval must be 100 ms to 1 min; in each lane, HandlerTimeout 100 ms to 5 min and Lease at least twice HandlerTimeout and at most 15 min; Assistant:Slots 1 to 8.")
            .ValidateOnStart();
        services.AddSingleton<JobHandlerRegistry>();
        services.AddSingleton<JobRunner>();
        services.AddScoped<JobStore>();
        services.AddScoped<JobEnqueuer>();
        services.AddScoped<JobLease>();
        services.AddHostedService<JobRunnerService>();
        return services;
    }

    /// <summary>Lets a module handle one kind of job, in the lane whose loops may claim it (ADR 0007).</summary>
    public static IServiceCollection AddJobHandler<THandler>(
        this IServiceCollection services, string kind, JobLane lane = JobLane.Delivery)
        where THandler : class, IJobHandler
    {
        services.AddScoped<THandler>();
        services.AddSingleton(new JobHandlerRegistration(kind, typeof(THandler), lane));
        return services;
    }
}
