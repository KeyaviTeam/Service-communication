using Atoo.Communication.Api.Calls.Agent;
using Atoo.Communication.Api.Calls.Api;
using Atoo.Communication.Api.Calls.Application;
using Atoo.Communication.Api.Calls.Media;
using Atoo.Communication.Api.Calls.Realtime;

namespace Atoo.Communication.Api.Calls;

/// <summary>Tout ce qui est propre aux appels, en un seul endroit.</summary>
public static class CallsSetup
{
    public static IServiceCollection AddCalls(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<LiveKitOptions>()
            .Bind(configuration.GetSection(LiveKitOptions.SectionName))
            .Validate(o => Uri.TryCreate(o.Url, UriKind.Absolute, out var url) && url.Scheme is "wss" or "ws",
                "LiveKit:Url doit être une adresse wss:// (ws:// en local uniquement).")
            .Validate(o => !string.IsNullOrWhiteSpace(o.ApiKey), "LiveKit:ApiKey est absent.")
            .Validate(o => o.ApiSecret.Length >= 32, "LiveKit:ApiSecret est absent ou trop court (32 caractères minimum).")
            .Validate(o => o.TokenLifetimeMinutes is >= 1 and <= 60, "LiveKit:TokenLifetimeMinutes doit être entre 1 et 60.")
            .ValidateOnStart();

        services.AddSingleton<LiveKitTokenIssuer>();
        services.AddSingleton<ICallNotifier, SignalRCallNotifier>();
        services.AddScoped<RingTargets>();
        services.AddScoped<RingProgression>();
        services.AddScoped<GuestCallService>();
        services.AddScoped<HotelCallService>();
        services.AddScoped<HotelSetupService>();
        services.AddScoped<ReceptionistSettingsService>();
        services.AddScoped<CallTimeouts>();
        services.AddVirtualReceptionist(configuration);
        services.AddHostedService<RingingTimer>();
        return services;
    }

    /// <summary>
    /// Réceptionniste virtuel. Fermé par défaut (VirtualReceptionist:Enabled) :
    /// sans configuration, le service démarre et se comporte comme avant.
    /// </summary>
    private static void AddVirtualReceptionist(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ReceptionistAgentOptions>()
            .Bind(configuration.GetSection(ReceptionistAgentOptions.SectionName))
            .Validate(o => o.OutboundTimeoutSeconds is >= 1 and <= 10, "VirtualReceptionist:OutboundTimeoutSeconds doit être entre 1 et 10.")
            // Ouvert, il faut l'empreinte de la clé du résumé : sans elle, aucun
            // résumé ne serait accepté et les demandes des voyageurs seraient perdues.
            .Validate(o => !o.Enabled || (o.SummaryKeySha256.Length == 64 && o.SummaryKeySha256.All(Uri.IsHexDigit)),
                "VirtualReceptionist:SummaryKeySha256 doit être l'empreinte SHA-256 (64 caractères hexadécimaux) de la clé du résumé.")
            .ValidateOnStart();
        services.AddOptions<ServiceAccountOptions>().Bind(configuration.GetSection(ServiceAccountOptions.SectionName));

        var timeout = TimeSpan.FromSeconds(Math.Clamp(
            configuration.GetValue($"{ReceptionistAgentOptions.SectionName}:OutboundTimeoutSeconds", 3), 1, 10));
        services.AddHttpClient(LiveKitAgentDispatcher.HttpClientName, c => c.Timeout = timeout);
        services.AddHttpClient(HttpHotelDirectory.HttpClientName, c => c.Timeout = timeout);
        services.AddHttpClient(HttpStayServicesClient.HttpClientName, c => c.Timeout = timeout);
        services.AddHttpClient(ServiceAccountTokens.HttpClientName, c => c.Timeout = timeout);

        services.AddSingleton<ServiceAccountTokens>();
        services.AddSingleton<IAgentDispatcher, LiveKitAgentDispatcher>();
        services.AddSingleton<IHotelDirectory, HttpHotelDirectory>();
        services.AddSingleton<IStayServicesClient, HttpStayServicesClient>();
        services.AddScoped<AgentHandOff>();
        services.AddScoped<AgentSummaryService>();
    }

    public static IEndpointRouteBuilder MapCalls(this IEndpointRouteBuilder routes) => routes.MapCallEndpoints();
}
