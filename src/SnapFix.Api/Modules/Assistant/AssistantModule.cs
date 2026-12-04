using SnapFix.Api.Modules.Assistant.Model;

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

        // Until the turns that use it exist, the script only gives up.
        services.AddSingleton<IAssistantModel>(new FakeAssistantModel(_ => new AssistantModelOutput.HandOff()));
        return services;
    }
}
