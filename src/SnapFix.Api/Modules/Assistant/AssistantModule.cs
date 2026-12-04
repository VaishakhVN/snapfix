using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Modules.Assistant.Model;
using SnapFix.Api.Modules.Conversations.Contracts;

namespace SnapFix.Api.Modules.Assistant;

public static class AssistantModule
{
    public const string ProviderKey = "Assistant:Provider";
    public const string FakeProvider = "Fake";

    /// <summary>Without a provider there is no model, and nothing can answer.</summary>
    public static IServiceCollection AddAssistantModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ReplyComposer>();
        services.AddScoped<IntakeLog>();
        services.AddOptions<UsageOptions>()
            .Bind(configuration.GetSection(UsageOptions.SectionName))
            .Validate(o => o.IsValid, $"{UsageOptions.SectionName} needs limits of zero or more.")
            .ValidateOnStart();
        services.AddScoped<ModelLedger>();

        var provider = configuration[ProviderKey];
        if (string.IsNullOrEmpty(provider))
        {
            return services;
        }

        if (provider != FakeProvider)
        {
            throw new InvalidOperationException($"{ProviderKey} must be '{FakeProvider}' or empty.");
        }

        // A script must never answer a real customer.
        if (!configuration.GetValue<bool>("Simulator:Enabled"))
        {
            throw new InvalidOperationException($"{ProviderKey} can be '{FakeProvider}' only with the simulator turned on.");
        }

        services.AddScoped<TurnTools>();
        services.AddSingleton<IHazardCheck, HazardCheck>();
        services.AddSingleton<TurnLimits>();
        services.AddScoped<TurnEndings>();
        services.AddScoped<IInboundMessageListener, TurnTrigger>();
        services.AddJobHandler<TurnRunner>(TurnRunner.Kind, JobLane.Assistant);
        services.AddSingleton<IAssistantModel>(new FakeAssistantModel(DemoScript.Next));
        return services;
    }
}
