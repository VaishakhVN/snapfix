namespace SnapFix.Api.Modules.Conversations;

public static class ConversationsModule
{
    public static IServiceCollection AddConversationsModule(this IServiceCollection services)
    {
        services.AddScoped<ChannelEndpointDirectory>();
        services.AddScoped<IngestInboundMessage>();
        return services;
    }
}
