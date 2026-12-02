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
        services.AddScoped<CallTimeouts>();
        services.AddHostedService<RingingTimer>();
        return services;
    }

    public static IEndpointRouteBuilder MapCalls(this IEndpointRouteBuilder routes) => routes.MapCallEndpoints();
}
