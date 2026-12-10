using Microsoft.Extensions.Options;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Modules.Assistant.Contracts;
using SnapFix.Api.Modules.Assistant.Model;
using SnapFix.Api.Modules.Assistant.Model.Anthropic;
using SnapFix.Api.Modules.Conversations.Contracts;

namespace SnapFix.Api.Modules.Assistant;

public static class AssistantModule
{
    public const string ProviderKey = "Assistant:Provider";
    public const string FakeProvider = "Fake";
    public const string AnthropicProvider = AnthropicModel.ProviderName;

    /// <summary>Without a provider there is no model, and nothing can answer.</summary>
    public static IServiceCollection AddAssistantModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ReplyComposer>();
        services.AddScoped<IntakeLog>();
        services.AddScoped<ICheckInIntake, CheckInIntake>();
        services.AddOptions<UsageOptions>()
            .Bind(configuration.GetSection(UsageOptions.SectionName))
            .Validate(o => o.IsValid, $"{UsageOptions.SectionName} needs limits of zero or more.")
            .ValidateOnStart();
        services.AddScoped<ModelLedger>();

        // The counter needs both without any model (ADR 0013).
        services.AddSingleton<IHazardCheck, HazardCheck>();
        services.AddScoped<ICustomerIntake, CustomerIntake>();

        var provider = configuration[ProviderKey];
        if (string.IsNullOrEmpty(provider))
        {
            return services;
        }

        if (provider is not (FakeProvider or AnthropicProvider))
        {
            throw new InvalidOperationException($"{ProviderKey} must be '{FakeProvider}', '{AnthropicProvider}' or empty.");
        }

        // No channel reaches a real customer yet, so no model may answer one: a script never, and a provider not before M8.
        if (!configuration.GetValue<bool>("Simulator:Enabled"))
        {
            throw new InvalidOperationException($"{ProviderKey} can be set only with the simulator turned on.");
        }

        services.AddScoped<TurnTools>();
        services.AddSingleton<TurnLimits>();
        services.AddScoped<TurnEndings>();
        services.AddScoped<IInboundMessageListener, TurnTrigger>();
        services.AddJobHandler<TurnRunner>(TurnRunner.Kind, JobLane.Assistant, label: "Assistant turn");
        if (provider == FakeProvider)
        {
            services.AddSingleton<IAssistantModel>(new FakeAssistantModel(DemoScript.Next));
            return services;
        }

        // ADR 0011. Nothing leaves the process unless Assistant:Anthropic:LiveAccess is set, whatever else is configured.
        services.AddOptions<AnthropicOptions>()
            .Bind(configuration.GetSection(AnthropicOptions.SectionName))
            .Validate(o => o.IsValid, $"{AnthropicOptions.SectionName} needs a model ID; with live access, also a key and both prices above zero.")
            .ValidateOnStart();
        services.AddSingleton(new AnthropicHandler(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }));
        services.AddSingleton(sp => new AnthropicTransport(
            sp.GetRequiredService<IOptions<AnthropicOptions>>(), sp.GetRequiredService<AnthropicHandler>().Handler));
        services.AddSingleton<ProviderReadiness>();
        services.AddHostedService<ProviderVerification>();
        services.AddSingleton<IAssistantModel, AnthropicModel>();
        return services;
    }
}
