using Microsoft.Extensions.Options;
using Atoo.Communication.Api.Calls.Agent;
using System.Security.Claims;
using Atoo.Communication.Api.Calls.Application;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;

namespace Atoo.Communication.Api.Calls.Api;

/// <summary>
/// Routes HTTP des appels (contrat, §5). Chaque route est mince : elle lit
/// QUI appelle dans le jeton (et, pour un employé, l'hôtel vérifié par sa
/// politique), jamais dans le corps ou l'URL, puis délègue.
/// </summary>
public static class CallEndpoints
{
    public const string Prefix = "/api/v1/communication";

    /// <summary>Identifiant du poste, envoyé par l'appareil au moment de prendre son service.</summary>
    public const string DeviceIdHeader = "X-Atoo-Device-Id";

    /// <summary>Secret du poste, remis une seule fois à l'enregistrement.</summary>
    public const string DeviceSecretHeader = "X-Atoo-Device-Secret";

    /// <summary>Clé partagée avec LiveKit (Agent Builder › Summary endpoint › en-têtes).</summary>
    public const string AgentKeyHeader = "X-Atoo-Agent-Key";

    /// <summary>Taille maximale du corps du résumé : de quoi tenir un résumé, pas plus.</summary>
    public const int AgentSummaryBodyLimit = 64 * 1024;

    public static IEndpointRouteBuilder MapCallEndpoints(this IEndpointRouteBuilder routes)
    {
        MapAgentRoutes(routes);

        MapGuestRoutes(routes.MapGroup($"{Prefix}/client").RequireAuthorization(AtooPolicies.Client));

        // Côté hôtel, chaque groupe exige sa permission sur l'hôtel désigné
        // par l'en-tête X-Establishment-Id (copie locale des droits).
        MapHotelCallRoutes(routes.MapGroup($"{Prefix}/hotel").RequireAuthorization(AtooPolicies.CallsAnswer));
        MapHotelSetupRoutes(routes.MapGroup($"{Prefix}/hotel").RequireAuthorization(AtooPolicies.CallsManage));
        return routes;
    }

    // ------------------------------------------------ Réceptionniste virtuel

    /// <summary>
    /// Résumé de fin d'appel envoyé par LiveKit. Sans jeton Keycloak (LiveKit
    /// n'en a pas) : la clé partagée est vérifiée AVANT de lire le corps.
    /// Mauvaise clé et option fermée donnent la même réponse.
    /// </summary>
    private static void MapAgentRoutes(IEndpointRouteBuilder routes)
    {
        routes.MapPost($"{Prefix}/agent/summary", async (
            HttpContext http, IOptions<ReceptionistAgentOptions> options, AgentSummaryService summaries, CancellationToken ct) =>
        {
            var settings = options.Value;
            if (!settings.Enabled || !settings.AcceptsSummaryKey(http.Request.Headers[AgentKeyHeader].ToString()))
            {
                return Results.Unauthorized();
            }

            // Lecture bornée, quel que soit le serveur devant (Kestrel applique
            // aussi la limite ci-dessous ; ceci vaut pour un corps sans longueur annoncée).
            var bytes = await ReadAtMostAsync(http.Request.Body, AgentSummaryBodyLimit, ct);
            if (bytes is null)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            AgentSummaryPayload? body;
            try
            {
                body = System.Text.Json.JsonSerializer.Deserialize<AgentSummaryPayload>(bytes);
            }
            catch (System.Text.Json.JsonException)
            {
                throw Invalid("Résumé illisible.");
            }
            if (body is null)
            {
                throw Invalid("Résumé absent.");
            }

            return await summaries.RecordAsync(body, ct)
                ? Results.NoContent()
                : throw new RuleException(RuleCode.CallNotFound, "Appel introuvable.");
        })
        .AllowAnonymous()
        .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(AgentSummaryBodyLimit));
    }

    /// <summary>Le corps entier s'il tient dans <paramref name="limit"/> octets ; sinon <c>null</c>.</summary>
    private static async Task<byte[]?> ReadAtMostAsync(Stream body, int limit, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                return null;
            }
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    // ------------------------------------------------------------ Voyageur

    private static void MapGuestRoutes(RouteGroupBuilder client)
    {
        client.MapGet("/stays/{reference}/call-availability", async (
            string reference, ClaimsPrincipal user, GuestCallService calls, CancellationToken ct) =>
        {
            var availability = await calls.CheckAsync(Guest(user), ValidReference(reference), ct);
            return new AvailabilityView(
                availability.Available,
                availability.Reason is { } reason ? ApiExceptionHandler.CodeOf(reason) : null);
        });

        client.MapPost("/stays/{reference}/calls", async (
            string reference, ClaimsPrincipal user, GuestCallService calls, CancellationToken ct) =>
        {
            var (call, media) = await calls.StartAsync(Guest(user), ValidReference(reference), ct);
            return TypedResults.Created($"{Prefix}/client/calls/{call.Id}", new StartedCallView(GuestCallView.From(call), media));
        });

        client.MapGet("/stays/{reference}/calls", async (
            string reference, ClaimsPrincipal user, GuestCallService calls, CancellationToken ct) =>
            (await calls.ListForStayAsync(Guest(user), ValidReference(reference), ct)).Select(GuestCallView.From));

        client.MapGet("/calls/{callId:guid}", async (Guid callId, ClaimsPrincipal user, GuestCallService calls, CancellationToken ct) =>
            GuestCallView.From(await calls.GetAsync(Guest(user), callId, ct)));

        client.MapPost("/calls/{callId:guid}/hangup", async (Guid callId, ClaimsPrincipal user, GuestCallService calls, CancellationToken ct) =>
            GuestCallView.From(await calls.HangUpAsync(Guest(user), callId, ct)));

        // Rappel de l'hôtel : décrocher (rend l'accès à la voix) ou refuser.
        client.MapPost("/calls/{callId:guid}/answer", async (Guid callId, ClaimsPrincipal user, GuestCallService calls, CancellationToken ct) =>
        {
            var (call, media) = await calls.AnswerHotelCallAsync(Guest(user), callId, ct);
            return new StartedCallView(GuestCallView.From(call), media);
        });

        client.MapPost("/calls/{callId:guid}/decline", async (Guid callId, ClaimsPrincipal user, GuestCallService calls, CancellationToken ct) =>
            GuestCallView.From(await calls.DeclineHotelCallAsync(Guest(user), callId, ct)));
    }

    // ------------------------------------------------- Hôtel : les appels

    private static void MapHotelCallRoutes(RouteGroupBuilder hotel)
    {
        hotel.MapGet("/calls", async (CallStatus? status, HttpContext http, HotelCallService calls, CancellationToken ct) =>
            (await calls.ListAsync(Hotel(http), status, ct)).Select(HotelCallView.From));

        hotel.MapPost("/calls/{callId:guid}/answer", async (Guid callId, HttpContext http, HotelCallService calls, CancellationToken ct) =>
        {
            var (call, media) = await calls.AnswerAsync(Hotel(http), Employee(http), callId, ct);
            return new AnsweredCallView(HotelCallView.From(call), media);
        });

        hotel.MapPost("/calls/{callId:guid}/decline", async (Guid callId, HttpContext http, HotelCallService calls, CancellationToken ct) =>
            HotelCallView.From(await calls.DeclineAsync(Hotel(http), Employee(http), callId, ct)));

        hotel.MapPost("/calls/{callId:guid}/hangup", async (Guid callId, HttpContext http, HotelCallService calls, CancellationToken ct) =>
            HotelCallView.From(await calls.HangUpAsync(Hotel(http), Employee(http), callId, ct)));

        hotel.MapPost("/calls/{callId:guid}/callback/claim", async (Guid callId, HttpContext http, HotelCallService calls, CancellationToken ct) =>
            HotelCallView.From(await calls.ClaimCallbackAsync(Hotel(http), Employee(http), callId, ct)));

        hotel.MapPost("/calls/{callId:guid}/callback/done", async (Guid callId, HttpContext http, HotelCallService calls, CancellationToken ct) =>
            HotelCallView.From(await calls.CompleteCallbackAsync(Hotel(http), Employee(http), callId, ct)));

        // « Appeler dans l'appli » : rappelle le voyageur de cet appel manqué.
        hotel.MapPost("/calls/{callId:guid}/callback/call", async (Guid callId, HttpContext http, HotelCallService calls, CancellationToken ct) =>
        {
            var (call, media) = await calls.CallBackAsync(Hotel(http), Employee(http), callId, ct);
            return TypedResults.Created($"{Prefix}/hotel/calls/{call.Id}", new AnsweredCallView(HotelCallView.From(call), media));
        });

        // « Appeler » depuis la fiche réservation : appelle le voyageur dans l'appli.
        hotel.MapPost("/reservations/{reference}/call", async (string reference, HttpContext http, HotelCallService calls, CancellationToken ct) =>
        {
            var (call, media) = await calls.CallGuestAsync(Hotel(http), Employee(http), reference, ct);
            return TypedResults.Created($"{Prefix}/hotel/calls/{call.Id}", new AnsweredCallView(HotelCallView.From(call), media));
        });

        // Prise de service : le poste prouve qu'il est autorisé par son secret.
        hotel.MapPost("/duty", async (
            HttpContext http,
            [FromHeader(Name = DeviceIdHeader)] string? deviceId,
            [FromHeader(Name = DeviceSecretHeader)] string? deviceSecret,
            HotelSetupService setup,
            CancellationToken ct) =>
        {
            var parsedId = Guid.TryParse(deviceId, out var id) ? id : (Guid?)null;
            return DutyView.From(await setup.StartDutyAsync(Hotel(http), Employee(http), parsedId, deviceSecret, ct));
        });

        hotel.MapGet("/duty", async (HttpContext http, HotelSetupService setup, CancellationToken ct) =>
            await setup.CurrentDutyAsync(Hotel(http), Employee(http), ct) is { } duty
                ? Results.Ok(DutyView.From(duty))
                : Results.NoContent());

        hotel.MapPost("/duty/heartbeat", async (HttpContext http, HotelSetupService setup, CancellationToken ct) =>
            DutyView.From(await setup.HeartbeatAsync(Hotel(http), Employee(http), ct)));

        hotel.MapDelete("/duty", async (HttpContext http, HotelSetupService setup, CancellationToken ct) =>
        {
            await setup.EndDutyAsync(Hotel(http), Employee(http), ct);
            return TypedResults.NoContent();
        });
    }

    // --------------------------------------- Hôtel : lignes et postes

    private static void MapHotelSetupRoutes(RouteGroupBuilder hotel)
    {
        hotel.MapGet("/lines", async (HttpContext http, HotelSetupService setup, CancellationToken ct) =>
            (await setup.ListLinesAsync(Hotel(http), ct)).Select(LineView.From));

        hotel.MapPost("/lines", async (LineRequest? body, HttpContext http, HotelSetupService setup, CancellationToken ct) =>
        {
            var line = await setup.CreateLineAsync(Hotel(http), Settings(body), ct);
            return TypedResults.Created($"{Prefix}/hotel/lines/{line.Id}", LineView.From(line));
        });

        hotel.MapPut("/lines/{lineId:guid}", async (Guid lineId, LineRequest? body, HttpContext http, HotelSetupService setup, CancellationToken ct) =>
            LineView.From(await setup.UpdateLineAsync(Hotel(http), lineId, Settings(body), ct)));

        hotel.MapPut("/lines/{lineId:guid}/members", async (Guid lineId, MembersRequest? body, HttpContext http, HotelSetupService setup, CancellationToken ct) =>
        {
            var members = body?.EmployeeIds ?? throw Invalid("La liste des membres est requise (vide pour tout retirer).");
            return LineView.From(await setup.SetMembersAsync(Hotel(http), lineId, members, ct));
        });

        // Réceptionniste virtuel : réglage de l'hôtel (même droit que les lignes).
        hotel.MapGet("/virtual-receptionist", async (HttpContext http, ReceptionistSettingsService receptionist, CancellationToken ct) =>
            ReceptionistView.From(await receptionist.GetAsync(Hotel(http), ct)));

        hotel.MapPut("/virtual-receptionist", async (ReceptionistRequest? body, HttpContext http, ReceptionistSettingsService receptionist, CancellationToken ct) =>
            ReceptionistView.From(await receptionist.SaveAsync(Hotel(http), Employee(http), ReceptionistSettings(body), ct)));

        hotel.MapGet("/devices", async (HttpContext http, HotelSetupService setup, CancellationToken ct) =>
            (await setup.ListDevicesAsync(Hotel(http), ct)).Select(DeviceView.From));

        hotel.MapPost("/devices", async (DeviceRequest? body, HttpContext http, HotelSetupService setup, CancellationToken ct) =>
        {
            var (device, secret) = await setup.RegisterDeviceAsync(Hotel(http), Employee(http), body?.Label ?? string.Empty, ct);
            return TypedResults.Created($"{Prefix}/hotel/devices/{device.Id}", new RegisteredDeviceView(DeviceView.From(device), secret));
        });

        hotel.MapDelete("/devices/{deviceId:guid}", async (Guid deviceId, HttpContext http, HotelSetupService setup, CancellationToken ct) =>
            DeviceView.From(await setup.RevokeDeviceAsync(Hotel(http), Employee(http), deviceId, ct)));
    }

    // --------------------------------------------------------- Outils

    // Les politiques ont déjà garanti ces identifiants : les « Require »
    // ne lèvent que si une route est un jour mal protégée (500, pas de fuite).
    private static Guid Guest(ClaimsPrincipal user) => CallerIdentity.RequireSubjectId(user);
    private static Guid Employee(HttpContext http) => CallerIdentity.RequireSubjectId(http.User);
    private static Guid Hotel(HttpContext http) => CallerIdentity.RequireHotelId(http);

    private static string ValidReference(string reference) => RequestGuards.ValidReference(reference);


    private static HotelSetupService.LineSettings Settings(LineRequest? body) => body is null
        ? throw Invalid("Les réglages de la ligne sont requis.")
        : new(body.Name ?? string.Empty, body.IsGuestEntry,
            body.RingTimeoutSeconds ?? (int)CallLine.DefaultRingTimeout.TotalSeconds, body.BackupLineId);

    private static ReceptionistSettingsService.Settings ReceptionistSettings(ReceptionistRequest? body) => body is null
        ? throw Invalid("Le réglage du réceptionniste est requis.")
        : new(body.Enabled, body.Mode ?? throw Invalid("Le mode du réceptionniste est requis."),
            HourOf(body.TeamOffFrom), HourOf(body.TeamOffUntil), body.Notes);

    /// <summary>« 22:00 » → 22 h ; vide → pas d'heure. Tout autre format est refusé.</summary>
    private static TimeOnly? HourOf(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null
        : TimeOnly.TryParseExact(value, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var hour)
            ? hour
            : throw new RuleException(RuleCode.InvalidReceptionistSettings, "Heure attendue au format HH:mm.");

    private static RuleException Invalid(string message) => new(RuleCode.InvalidRequest, message);
}
