using System.Text.Json.Serialization;
using Atoo.Communication.Api.Calls.Application;
using Atoo.Communication.Api.Realtime;
using Atoo.Communication.Api.Security;
using Microsoft.Extensions.Options;

namespace Atoo.Communication.Api.Common;

/// <summary>Ce que les appels et les messages partagent : réservations, temps réel, erreurs, horloge.</summary>
public static class SharedSetup
{
    public static IServiceCollection AddCommunicationShared(this IServiceCollection services, IConfiguration configuration)
    {
        // Comme pour la base et le JWT : une configuration incomplète
        // empêche le démarrage, au lieu d'un échec au premier voyageur.
        services.AddOptions<ReservationServiceOptions>()
            .Bind(configuration.GetSection(ReservationServiceOptions.SectionName))
            .Validate(o => Uri.TryCreate(o.BaseUrl, UriKind.Absolute, out var url) && url.Scheme is "https" or "http",
                "ReservationService:BaseUrl doit être une adresse http(s) absolue.")
            .Validate(o => o.StayPath.Contains("{reference}", StringComparison.Ordinal),
                "ReservationService:StayPath doit contenir {reference}.")
            .Validate(o => o.TimeoutSeconds is >= 1 and <= 30, "ReservationService:TimeoutSeconds doit être entre 1 et 30.")
            .ValidateOnStart();

        services.AddHttpClient<IStayDirectory, HttpStayDirectory>((provider, http) =>
        {
            var options = provider.GetRequiredService<IOptions<ReservationServiceOptions>>().Value;
            http.BaseAddress = new Uri(options.BaseUrl);
            http.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        });

        services.AddSingleton(TimeProvider.System);
        services.AddExceptionHandler<RuleProblemHandler>();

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
        routes.MapHub<CommunicationHub>(AtooAuthentication.RealtimePath);
        return routes;
    }
}
