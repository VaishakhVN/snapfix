using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Counter;
using SnapFix.Api.Modules.Conversations.Delivery;
using SnapFix.Api.Modules.Conversations.Photos;

namespace SnapFix.Api.Modules.Conversations;

public static class ConversationsModule
{
    public static IServiceCollection AddConversationsModule(this IServiceCollection services)
    {
        services.AddScoped<ChannelEndpointDirectory>();
        services.AddScoped<IngestInboundMessage>();
        services.AddScoped<ContactConsent>();
        services.AddScoped<IConversationLock, ConversationLock>();
        services.AddScoped<IBookingConversations, BookingConversations>();
        services.AddScoped<ITurnConversations, TurnConversations>();
        services.AddScoped<SaveReply>();
        services.AddScoped<IOutboundChannel, SimulatedChannel>();
        services.AddScoped<IOutboundChannel, CounterChannel>();
        services.AddScoped<CounterSessions>();
        services.AddJobHandler<DeliverReply>(DeliverReply.Kind);
        services.AddSingleton<PhotoDecodeGate>();
        services.AddSingleton<PhotoProcessor>();
        services.AddSingleton<ModelImagePreparer>();
        services.AddScoped<ITurnPhotos, TurnPhotos>();
        services.AddJobHandler<DeleteUnreferencedPhoto>(DeleteUnreferencedPhoto.Kind);
        return services;
    }
}
