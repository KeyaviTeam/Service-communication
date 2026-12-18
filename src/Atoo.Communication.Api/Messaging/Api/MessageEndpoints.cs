using System.Security.Claims;
using Atoo.Communication.Api.Messaging.Application;
using Atoo.Communication.Api.Messaging.Domain;
using Atoo.Communication.Api.Security;

namespace Atoo.Communication.Api.Messaging.Api;

/// <summary>
/// Routes HTTP des messages (contrat des messages, §5). Comme pour les
/// appels : QUI agit est lu dans le jeton (et l'hôtel d'un employé, dans ses
/// droits vérifiés), jamais dans l'URL ou le corps.
/// </summary>
/// <remarks>
/// Les trois côtés partagent les mêmes routes de conversation
/// (<c>/{côté}/conversations/{id}/…</c>) : seul change le participant, et
/// c'est la conversation qui dit s'il y a sa place.
/// </remarks>
public static class MessageEndpoints
{
    public const string Prefix = "/api/v1/communication";

    public static IEndpointRouteBuilder MapMessageEndpoints(this IEndpointRouteBuilder routes)
    {
        var client = routes.MapGroup($"{Prefix}/client").RequireAuthorization(AtooPolicies.Client);
        var hotel = routes.MapGroup($"{Prefix}/hotel").RequireAuthorization(AtooPolicies.MessagesReply);
        var support = routes.MapGroup($"{Prefix}/support").RequireAuthorization(AtooPolicies.SupportConversations);

        // Voyageur.
        client.MapGet("/conversations", (ClaimsPrincipal user, MessagingService messaging, CancellationToken ct) =>
            messaging.ListForGuestAsync(CallerIdentity.RequireSubjectId(user), ct));

        client.MapGet("/stays/{reference}/conversation", async (
            string reference, ClaimsPrincipal user, MessagingService messaging, CancellationToken ct) =>
            await messaging.OpenStayAsync(
                CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference), ct));

        client.MapGet("/support/conversation", (ClaimsPrincipal user, MessagingService messaging, CancellationToken ct) =>
            messaging.OpenGuestSupportAsync(CallerIdentity.RequireSubjectId(user), ct));

        MapConversationRoutes(client, http => Participant.Guest(CallerIdentity.RequireSubjectId(http.User)));

        // Hôtel.
        hotel.MapGet("/conversations", (string? filter, HttpContext http, MessagingService messaging, CancellationToken ct) =>
            messaging.ListForHotelAsync(CallerIdentity.RequireHotelId(http), ToHandle(filter), ct));

        hotel.MapGet("/support/conversation", (HttpContext http, MessagingService messaging, CancellationToken ct) =>
            messaging.OpenHotelSupportAsync(CallerIdentity.RequireHotelId(http), ct));

        MapConversationRoutes(hotel, http =>
            Participant.HotelEmployee(CallerIdentity.RequireSubjectId(http.User), CallerIdentity.RequireHotelId(http)));

        // Support ATOO.
        support.MapGet("/conversations", (string? filter, string? kind, ClaimsPrincipal user, MessagingService messaging, CancellationToken ct) =>
            messaging.ListForSupportAsync(SupportKind(kind), ToHandle(filter), ct));

        MapConversationRoutes(support, http => Participant.AtooAgent(CallerIdentity.RequireSubjectId(http.User)));

        return routes;
    }

    /// <summary>Lire, écrire, marquer lu : identique pour les trois côtés.</summary>
    private static void MapConversationRoutes(RouteGroupBuilder side, Func<HttpContext, Participant> participantOf)
    {
        side.MapGet("/conversations/{conversationId:guid}", (
            Guid conversationId, HttpContext http, MessagingService messaging, CancellationToken ct) =>
            messaging.GetAsync(participantOf(http), conversationId, ct));

        side.MapGet("/conversations/{conversationId:guid}/messages", (
            Guid conversationId, Guid? before, HttpContext http, MessagingService messaging, CancellationToken ct) =>
            messaging.PageAsync(participantOf(http), conversationId, before, ct));

        side.MapPost("/conversations/{conversationId:guid}/messages", async (
            Guid conversationId, PostMessageRequest? body, HttpContext http, MessagingService messaging, CancellationToken ct) =>
        {
            var request = body ?? throw new RuleException(RuleCode.InvalidRequest, "Message requis.");
            var posted = await messaging.PostAsync(participantOf(http), conversationId, request, ct);
            // 201 pour un nouveau message, 200 pour un renvoi déjà enregistré.
            return posted.Created
                ? Results.Created($"{http.Request.Path}/{posted.Message.Id}", posted)
                : Results.Ok(posted);
        });

        side.MapPost("/conversations/{conversationId:guid}/read", (
            Guid conversationId, MarkReadRequest? body, HttpContext http, MessagingService messaging, CancellationToken ct) =>
            messaging.MarkReadAsync(participantOf(http), conversationId,
                body?.MessageId ?? throw new RuleException(RuleCode.InvalidRequest, "Message lu requis."), ct));

        // « Traité » sans répondre : réservé à l'équipe qui répond (refusé au demandeur).
        side.MapPost("/conversations/{conversationId:guid}/handled", (
            Guid conversationId, HttpContext http, MessagingService messaging, CancellationToken ct) =>
            messaging.MarkHandledAsync(participantOf(http), conversationId, ct));
    }

    private static bool ToHandle(string? filter) => filter switch
    {
        null or "" or "all" => false,
        "to-handle" => true,
        _ => throw new RuleException(RuleCode.InvalidRequest, "Filtre inconnu : « to-handle » ou « all »."),
    };

    private static ConversationKind? SupportKind(string? kind) => kind switch
    {
        null or "" => null,
        "guest" => ConversationKind.GuestSupport,
        "hotel" => ConversationKind.HotelSupport,
        _ => throw new RuleException(RuleCode.InvalidRequest, "Type inconnu : « guest » ou « hotel »."),
    };
}
