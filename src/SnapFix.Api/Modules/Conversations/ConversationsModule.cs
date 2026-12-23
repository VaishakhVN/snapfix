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
        services.AddScoped<ICheckInConversations, CheckInConversations>();
        services.AddScoped<ITurnConversations, TurnConversations>();
        services.AddScoped<SaveReply>();
        services.AddScoped<IOutboundChannel, SimulatedChannel>();
        services.AddScoped<IOutboundChannel, CounterChannel>();
        services.AddScoped<CounterSessions>();
        services.AddScoped<ICounterIntakeCloser, CounterIntakeCloser>();
        services.AddJobHandler<DeliverReply>(DeliverReply.Kind, label: "Reply delivery");
        services.AddSingleton<PhotoDecodeGate>();
        services.AddSingleton<PhotoProcessor>();
        services.AddSingleton<ModelImagePreparer>();
        services.AddScoped<ITurnPhotos, TurnPhotos>();
        // Safe to run again (it deletes only an unreferenced photo, and only from SnapFix's own store), so an owner may retry it.
        services.AddJobHandler<DeleteUnreferencedPhoto>(
            DeleteUnreferencedPhoto.Kind, manualAction: JobManualAction.Retry, label: "Photo clean-up");
        return services;
    }
}
