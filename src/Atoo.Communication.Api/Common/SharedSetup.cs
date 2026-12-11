using System.Text.Json.Serialization;
using Atoo.Communication.Api.Calls.Application;
using Atoo.Communication.Api.Events;
using Atoo.Communication.Api.Realtime;
using Atoo.Communication.Api.Security;
using Atoo.Communication.Api.Staff;
using Atoo.Communication.Api.Stays;

namespace Atoo.Communication.Api.Common;

/// <summary>
/// Ce que les appels et les messages partagent : réservations, droits du
/// personnel (par RabbitMQ), temps réel, erreurs, horloge.
/// </summary>
public static class SharedSetup
{
    public static IServiceCollection AddCommunicationShared(this IServiceCollection services, IConfiguration configuration)
    {
        // Comme pour la base et Keycloak : une configuration incomplète
        // empêche le démarrage, au lieu d'un échec au premier voyageur.
        services.AddOptions<StayOptions>()
            .Bind(configuration.GetSection(StayOptions.SectionName))
            .Validate(o => o.IsValid(), "Stays:DefaultTimeZone doit être un fuseau IANA connu (ex. Africa/Abidjan).")
            .ValidateOnStart();

        services.AddOptions<RabbitMqOptions>()
            .Bind(configuration.GetSection(RabbitMqOptions.SectionName))
            .Validate(o => o.IsValid(),
                "RabbitMq : Host, VirtualHost, UserName et Password requis (mot de passe par l'environnement), "
                + "Prefetch entre 10 et 50, et seulement des files communication.*.")
            .ValidateOnStart();
        services.AddHostedService<RabbitMqConsumer>();
        services.AddScoped<MessageProcessor>();
        // Notifications push (outbox → notification.send du service Notification).
        services.AddHostedService<OutboxPublisher>();
        services.AddScoped<OutboxDispatcher>();
        services.AddScoped<StaffAccessService>();
        services.AddHttpContextAccessor();

        services.AddScoped<StayEventService>();
        services.AddScoped<IStayDirectory, DbStayDirectory>();

        services.AddSingleton(TimeProvider.System);
        services.AddExceptionHandler<ApiExceptionHandler>();

        // États en toutes lettres (« Ringing », « Stay »), pas en chiffres :
        // lisible par n'importe quel langage, et stable si on réordonne une énumération.
        services.ConfigureHttpJsonOptions(json => json.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        services.AddSignalR(signalR =>
        {
            // Le canal ne reçoit rien des applications : on borne au plus bas.
            signalR.MaximumReceiveMessageSize = 4 * 1024;
            signalR.EnableDetailedErrors = false;
        }).AddJsonProtocol(json => json.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

        return services;
    }

    public static IEndpointRouteBuilder MapCommunicationHub(this IEndpointRouteBuilder routes)
    {
        routes.MapHub<CommunicationHub>(KeycloakAuthentication.RealtimePath, hub =>
            {
                // La connexion se ferme quand le jeton qui l'a ouverte expire :
                // l'appli se reconnecte avec un jeton neuf, et des droits
                // retirés entre-temps sont alors appliqués.
                hub.CloseOnAuthenticationExpiration = true;
            })
            .RequireAuthorization(AtooPolicies.Realtime);
        return routes;
    }
}
