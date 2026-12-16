using System.Globalization;
using System.Text.Json;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Messaging.Application;
using Atoo.Communication.Api.Messaging.Domain;
using Atoo.Communication.Api.Persistence;

namespace Atoo.Communication.Api.Events;

/// <summary>
/// Les notifications push du service, par la commande <c>notification.send</c>
/// (canal PUSH, modèle <c>free</c>) du service Notification : il détient les
/// téléphones des voyageurs (jetons Expo) et les appareils Business.
/// </summary>
/// <remarks>
/// <para>
/// <b>Deux destinataires possibles.</b> Un voyageur (<c>recipient.subject</c>)
/// ou la réception d'un hôtel (<c>recipient.establishment</c> et
/// <c>variables.type</c>) : Notification écrit alors dans la boîte de ceux qui
/// suivent les réservations et prévient leurs appareils Business.
/// </para>
/// <para>
/// <b>Données personnelles.</b> Le texte ne contient que ce que le
/// destinataire verrait de toute façon dans l'application : le début du
/// message, le nom du voyageur et sa chambre pour l'hôtel. Rien dans les journaux.
/// </para>
/// </remarks>
public static class PushCommands
{
    public const string Type = "notification.send";
    public const int Version = 1;
    public const string Exchange = "atoo.commands";
    public const string RoutingKey = "notification.send.v1";
    public const string Producer = "communication-service";

    /// <summary>Types acceptés par Notification pour la boîte d'un hôtel.</summary>
    public const string GuestMessageType = "GUEST_MESSAGE";
    public const string MissedCallType = "MISSED_CALL";

    /// <summary>
    /// Types d'un push vers le voyageur pour un rappel de l'hôtel. Notification
    /// envoie les deux premiers « données seules », en priorité haute et avec
    /// une durée de vie courte : l'appli fait sonner, ou se tait.
    /// </summary>
    public const string IncomingCallType = "INCOMING_CALL";
    public const string CallEndedType = "CALL_ENDED";
    public const string HotelMissedCallType = "HOTEL_MISSED_CALL";

    /// <summary>
    /// Le push pour un message reçu, ou <c>null</c> quand personne n'est à
    /// prévenir par push (côté ATOO : l'équipe lit le back-office).
    /// </summary>
    public static OutboxMessage? ForMessage(MessagePushEvent pushEvent, DateTimeOffset now)
    {
        var correlationId = pushEvent.MessageId.ToString();
        return pushEvent.RecipientSide switch
        {
            ConversationSide.Guest when pushEvent.GuestId is { } guest => ToGuest(
                guest,
                pushEvent.Kind == ConversationKind.GuestSupport ? "Message d'ATOO" : "Message de l'hôtel",
                pushEvent.Preview,
                pushEvent.Reference,
                correlationId,
                now),
            ConversationSide.Hotel when pushEvent.HotelId is { } hotel => ToReception(
                hotel,
                GuestMessageType,
                string.IsNullOrWhiteSpace(pushEvent.GuestName) ? "Message d'un voyageur" : $"Message de {pushEvent.GuestName}",
                pushEvent.Preview,
                pushEvent.Reference,
                correlationId,
                now),
            _ => null,
        };
    }

    /// <summary>Le push « appel manqué » pour la réception de l'hôtel appelé.</summary>
    public static OutboxMessage ForMissedCall(GuestCall call, DateTimeOffset now)
    {
        var who = string.IsNullOrWhiteSpace(call.RoomNumber) ? call.CallerName : $"{call.CallerName} (ch. {call.RoomNumber})";
        return ToReception(
            call.EstablishmentId,
            MissedCallType,
            "Appel manqué",
            $"{who} a appelé à {HotelClock(call.CreatedAt)}.",
            call.ReservationReference,
            call.Id.ToString(),
            now);
    }

    /// <summary>
    /// « La réception vous appelle » : fait sonner le téléphone du voyageur.
    /// <c>expiresAt</c> dit jusqu'à quand sonner ; un push arrivé plus tard
    /// est ignoré (par Notification et par l'appli).
    /// </summary>
    public static OutboxMessage ForIncomingCall(GuestCall call, DateTimeOffset now) =>
        ToGuest(call.CallerId, call.HotelName ?? "Votre hôtel", "La réception vous appelle", call.ReservationReference,
            call.Id.ToString(), now, new()
            {
                ["type"] = IncomingCallType,
                ["callId"] = call.Id.ToString(),
                ["expiresAt"] = Iso(call.RingDeadline),
            });

    /// <summary>Le rappel ne sonne plus (l'employé a raccroché) : l'appli arrête de sonner.</summary>
    public static OutboxMessage ForCallEnded(GuestCall call, DateTimeOffset now) =>
        ToGuest(call.CallerId, call.HotelName ?? "Votre hôtel", "Appel terminé", call.ReservationReference,
            call.Id.ToString(), now, new()
            {
                ["type"] = CallEndedType,
                ["callId"] = call.Id.ToString(),
            });

    /// <summary>Le voyageur n'a pas décroché le rappel : notification ordinaire, à relire plus tard.</summary>
    public static OutboxMessage ForHotelMissedCall(GuestCall call, DateTimeOffset now) =>
        ToGuest(call.CallerId,
            call.HotelName is { } hotel ? $"Appel manqué · {hotel}" : "Appel manqué",
            "La réception a essayé de vous joindre.",
            call.ReservationReference, call.Id.ToString(), now, new()
            {
                ["type"] = HotelMissedCallType,
                ["callId"] = call.Id.ToString(),
            });

    private static OutboxMessage ToGuest(
        Guid guest, string title, string body, string? reference, string correlationId, DateTimeOffset now,
        Dictionary<string, string?>? extra = null)
    {
        var variables = new Dictionary<string, string?> { ["title"] = title, ["body"] = body, ["reference"] = reference };
        foreach (var (key, value) in extra ?? [])
        {
            variables[key] = value;
        }
        return Build(new { subject = guest, establishment = (Guid?)null, email = (string?)null, phone = (string?)null },
            variables, correlationId, now);
    }

    private static OutboxMessage ToReception(
        Guid establishment, string type, string title, string body, string? reference, string correlationId, DateTimeOffset now) =>
        Build(new { subject = (Guid?)null, establishment, email = (string?)null, phone = (string?)null },
            new Dictionary<string, string?> { ["type"] = type, ["title"] = title, ["body"] = body, ["reference"] = reference },
            correlationId, now);

    /// <summary>L'enveloppe commune (règle RabbitMQ d'atoo-infra), prête à partir par l'outbox.</summary>
    private static OutboxMessage Build(object recipient, Dictionary<string, string?> variables, string correlationId, DateTimeOffset now)
    {
        // Pas de référence : Notification l'accepte absente, on n'envoie pas de null.
        if (variables["reference"] is null)
        {
            variables.Remove("reference");
        }

        var messageId = Guid.CreateVersion7(now);
        var envelope = new
        {
            messageId,
            type = Type,
            version = Version,
            occurredAt = Iso(now),
            producer = Producer,
            correlationId,
            data = new
            {
                channel = "PUSH",
                recipient,
                template = "free",
                locale = "fr",
                variables,
            },
        };
        return OutboxMessage.Create(messageId, Exchange, RoutingKey, Type, correlationId, JsonSerializer.Serialize(envelope), now);
    }

    private static string Iso(DateTimeOffset instant) =>
        instant.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    /// « 8 h 20 », à l'heure d'Abidjan (UTC, sans heure d'été). Écrit à la main :
    /// le texte ne dépend pas des cultures installées dans l'image.
    /// </summary>
    private static string HotelClock(DateTimeOffset instant)
    {
        var time = instant.UtcDateTime;
        return time.Minute == 0 ? $"{time.Hour} h" : $"{time.Hour} h {time.Minute:00}";
    }
}
