using Atoo.Communication.Api.Messaging.Api;
using Atoo.Communication.Api.Messaging.Application;
using Atoo.Communication.Api.Messaging.Realtime;

namespace Atoo.Communication.Api.Messaging;

/// <summary>Tout ce qui est propre aux messages, en un seul endroit.</summary>
public static class MessagingSetup
{
    public static IServiceCollection AddMessaging(this IServiceCollection services)
    {
        services.AddSingleton<IMessageNotifier, SignalRMessageNotifier>();
        // À remplacer quand l'équipe aura décidé qui envoie les push (contrat des messages, §7).
        services.AddSingleton<IMessagePush, LogOnlyMessagePush>();
        services.AddScoped<MessagingService>();
        return services;
    }

    public static IEndpointRouteBuilder MapMessaging(this IEndpointRouteBuilder routes) => routes.MapMessageEndpoints();
}
