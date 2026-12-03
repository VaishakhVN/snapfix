namespace SnapFix.Api.Infrastructure.Jobs;

public static class JobsRegistration
{
    public static IServiceCollection AddJobs(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<JobOptions>()
            .Bind(configuration.GetSection(JobOptions.SectionName))
            .Validate(o => o.IsValid, "Jobs: PollInterval must be 100 ms to 1 min, HandlerTimeout 100 ms to 5 min, and Lease at least twice HandlerTimeout and at most 15 min.")
            .ValidateOnStart();
        services.AddSingleton<JobHandlerRegistry>();
        services.AddSingleton<JobRunner>();
        services.AddScoped<JobStore>();
        services.AddScoped<JobEnqueuer>();
        services.AddScoped<JobLease>();
        services.AddHostedService<JobRunnerService>();
        return services;
    }

    /// <summary>Lets a module handle one kind of job.</summary>
    public static IServiceCollection AddJobHandler<THandler>(this IServiceCollection services, string kind)
        where THandler : class, IJobHandler
    {
        services.AddScoped<THandler>();
        services.AddSingleton(new JobHandlerRegistration(kind, typeof(THandler)));
        return services;
    }
}
