using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Modules.Conversations.Photos;

namespace SnapFix.Api.Modules.Conversations;

public static class ConversationsModule
{
    public static IServiceCollection AddConversationsModule(this IServiceCollection services)
    {
        services.AddScoped<ChannelEndpointDirectory>();
        services.AddScoped<IngestInboundMessage>();
        services.AddSingleton<PhotoDecodeGate>();
        services.AddSingleton<PhotoProcessor>();
        services.AddJobHandler<DeleteUnreferencedPhoto>(DeleteUnreferencedPhoto.Kind);
        return services;
    }
}
