using Atoo.Communication.Api.Calls.Domain;

namespace Atoo.Communication.Api.Messaging.Domain;

/// <summary>Les trois sortes de conversations (contrat des messages, §1).</summary>
public enum ConversationKind
{
    /// <summary>Un voyageur et son hôtel, pour une réservation.</summary>
    Stay,

    /// <summary>Un voyageur et l'équipe ATOO.</summary>
    GuestSupport,

    /// <summary>Un hôtel et l'équipe ATOO.</summary>
    HotelSupport,
}

/// <summary>Un côté d'une conversation : on écrit au nom d'une équipe, pas d'une personne.</summary>
public enum ConversationSide
{
    Guest,
    Hotel,
    Atoo,
}

public enum ParticipantKind
{
    Guest,
    HotelEmployee,
    AtooAgent,
}

/// <summary>
/// Qui agit, tel que le dit son jeton. Les permissions (<c>messages.reply</c>,
/// <c>support.conversations</c>) sont vérifiées AVANT, par les politiques
/// d'accès : ici, on ne décide que du côté de la conversation.
/// </summary>
public sealed record Participant(ParticipantKind Kind, Guid Id, Guid? HotelId)
{
    public static Participant Guest(Guid guestId) => new(ParticipantKind.Guest, guestId, null);
    public static Participant HotelEmployee(Guid employeeId, Guid hotelId) => new(ParticipantKind.HotelEmployee, employeeId, hotelId);
    public static Participant AtooAgent(Guid agentId) => new(ParticipantKind.AtooAgent, agentId, null);
}

/// <summary>
/// Une conversation entre deux côtés : le « demandeur » (voyageur, ou hôtel
/// qui écrit au support) et l'« équipe » qui lui répond (hôtel ou ATOO).
/// </summary>
public sealed class Conversation
{
    /// <summary>On peut écrire à l'hôtel jusqu'à 7 jours après le départ (objet oublié, facture).</summary>
    public const int DaysAfterCheckOut = 7;

    private Conversation()
    {
    }

    public Guid Id { get; private set; }
    public ConversationKind Kind { get; private set; }

    /// <summary>Voyageur (séjour et support voyageur).</summary>
    public Guid? GuestId { get; private set; }

    /// <summary>Hôtel (séjour et support hôtel).</summary>
    public Guid? EstablishmentId { get; private set; }

    /// <summary>Réservation (séjour seulement).</summary>
    public string? ReservationReference { get; private set; }

    /// <summary>Nom du voyageur, pour la boîte de réception de l'hôtel (séjour seulement).</summary>
    public string? GuestName { get; private set; }

    /// <summary>Au-delà, la conversation reste lisible mais on ne peut plus y écrire. <c>null</c> : toujours ouverte.</summary>
    public DateTimeOffset? WritableUntil { get; private set; }

    /// <summary>
    /// Séjour seulement : le VOYAGEUR ne peut plus écrire à partir de cet
    /// instant (heure de départ passée ou départ enregistré). L'hôtel, lui,
    /// peut encore lui écrire jusqu'à <see cref="WritableUntil"/> (objet
    /// oublié, facture). <c>null</c> : heure de départ pas encore connue.
    /// </summary>
    public DateTimeOffset? GuestWritableUntil { get; private set; }

    /// <summary>Réservation annulée, refusée ou expirée.</summary>
    public bool IsCancelled { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? LastMessageAt { get; private set; }
    public ConversationSide? LastMessageSide { get; private set; }

    /// <summary>Début du dernier message, pour les listes (jamais plus de <see cref="MessageRules.PreviewLength"/> caractères).</summary>
    public string? LastMessagePreview { get; private set; }

    // « Lu jusqu'à » de chaque côté : numéro du dernier message lu (ordre
    // d'arrivée en base) et son identifiant, pour l'afficher (« Vu »).
    public long RequesterReadUpTo { get; private set; }
    public Guid? RequesterReadMessageId { get; private set; }
    public long TeamReadUpTo { get; private set; }
    public Guid? TeamReadMessageId { get; private set; }

    /// <summary>Version de ligne (xmin) : deux lectures simultanées ne s'écrasent pas.</summary>
    public uint Version { get; private set; }

    /// <summary>Côté qui écrit en premier : voyageur, ou hôtel quand il écrit au support.</summary>
    public ConversationSide RequesterSide => Kind == ConversationKind.HotelSupport ? ConversationSide.Hotel : ConversationSide.Guest;

    /// <summary>Côté qui répond : l'hôtel pour un séjour, ATOO pour le support.</summary>
    public ConversationSide TeamSide => Kind == ConversationKind.Stay ? ConversationSide.Hotel : ConversationSide.Atoo;

    /// <summary>
    /// Quand l'équipe a marqué la conversation « traitée » sans répondre (la
    /// demande est réglée autrement). Un nouveau message du demandeur la remet
    /// « à traiter ».
    /// </summary>
    public DateTimeOffset? TeamHandledAt { get; private set; }

    /// <summary>« À traiter » : le dernier mot est au demandeur, et l'équipe ne l'a pas marqué traité depuis.</summary>
    public bool IsAwaitingTeam => LastMessageSide == RequesterSide && TeamHandledAt is null;

    /// <summary>
    /// « Traité » : seule l'équipe qui répond peut le dire, et seulement quand
    /// la conversation attend une réponse.
    /// </summary>
    /// <returns>Vrai si la conversation vient de sortir des « à traiter ».</returns>
    public bool MarkHandled(ConversationSide side, DateTimeOffset now)
    {
        if (side != TeamSide)
        {
            throw new RuleException(RuleCode.InvalidRequest, "Seule l'équipe qui répond peut marquer une conversation traitée.");
        }
        if (!IsAwaitingTeam)
        {
            return false;
        }
        TeamHandledAt = now;
        return true;
    }

    public static Conversation ForStay(StayContext stay, Guid guestId, DateTimeOffset now)
    {
        var conversation = new Conversation
        {
            Id = Guid.CreateVersion7(now),
            Kind = ConversationKind.Stay,
            GuestId = guestId,
            EstablishmentId = stay.EstablishmentId,
            ReservationReference = stay.Reference,
            CreatedAt = now,
        };
        conversation.Refresh(stay);
        return conversation;
    }

    public static Conversation ForGuestSupport(Guid guestId, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        Kind = ConversationKind.GuestSupport,
        GuestId = guestId,
        CreatedAt = now,
    };

    public static Conversation ForHotelSupport(Guid hotelId, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        Kind = ConversationKind.HotelSupport,
        EstablishmentId = hotelId,
        CreatedAt = now,
    };

    /// <summary>
    /// Met à jour ce qui dépend de la réservation (dates modifiées, annulation),
    /// chaque fois que le voyageur ouvre la conversation.
    /// </summary>
    public void Refresh(StayContext stay)
    {
        if (Kind != ConversationKind.Stay || !string.Equals(stay.Reference, ReservationReference, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Ce séjour n'est pas celui de la conversation.", nameof(stay));
        }

        GuestName = stay.GuestName;
        IsCancelled = stay.IsCancelled;
        FollowStay(stay.CheckOut, stay.GuestContactEndsAt, stay.HotelTimeZone);
    }

    /// <summary>
    /// Suit la fin du séjour : date de départ (prolongation comprise) et fin
    /// du contact du voyageur. Appelé à l'ouverture par le voyageur, et à
    /// chaque départ, départ passé ou prolongation reçus d'Hébergement.
    /// </summary>
    public void FollowStay(DateOnly checkOut, DateTimeOffset? guestContactEndsAt, TimeZoneInfo hotelTimeZone)
    {
        if (Kind != ConversationKind.Stay)
        {
            throw new InvalidOperationException("Seule une conversation de séjour suit un séjour.");
        }

        // Fin du 7e jour après le départ, à minuit HEURE DE L'HÔTEL.
        var lastDayEnd = checkOut.AddDays(DaysAfterCheckOut + 1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        WritableUntil = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(lastDayEnd, hotelTimeZone), TimeSpan.Zero);
        GuestWritableUntil = guestContactEndsAt;
    }

    /// <summary>De quel côté est ce participant, ou <c>null</c> s'il n'a rien à faire ici.</summary>
    public ConversationSide? SideOf(Participant participant) => participant.Kind switch
    {
        ParticipantKind.Guest when Kind is ConversationKind.Stay or ConversationKind.GuestSupport
            && GuestId == participant.Id => ConversationSide.Guest,

        ParticipantKind.HotelEmployee when Kind is ConversationKind.Stay or ConversationKind.HotelSupport
            && participant.HotelId is not null && EstablishmentId == participant.HotelId => ConversationSide.Hotel,

        ParticipantKind.AtooAgent when Kind is ConversationKind.GuestSupport or ConversationKind.HotelSupport
            => ConversationSide.Atoo,

        _ => null,
    };

    public bool CanWrite(DateTimeOffset now) => !IsCancelled && (WritableUntil is null || now < WritableUntil);

    /// <summary>
    /// Ce côté peut-il écrire ? Comme <see cref="CanWrite(DateTimeOffset)"/>,
    /// et, pour le voyageur d'un séjour, pas après l'heure de départ.
    /// </summary>
    public bool CanWrite(ConversationSide side, DateTimeOffset now) =>
        CanWrite(now) && !IsGuestClosed(side, now);

    /// <summary>Jusqu'à quand ce côté peut écrire (le plus tôt des deux limites pour le voyageur d'un séjour).</summary>
    public DateTimeOffset? WritableUntilFor(ConversationSide side) =>
        side == ConversationSide.Guest && Kind == ConversationKind.Stay
            && GuestWritableUntil is { } guestEnd && (WritableUntil is null || guestEnd < WritableUntil)
            ? guestEnd
            : WritableUntil;

    /// <summary>Le voyageur d'un séjour dont l'heure de départ est passée (ou le départ enregistré).</summary>
    private bool IsGuestClosed(ConversationSide side, DateTimeOffset now) =>
        side == ConversationSide.Guest && Kind == ConversationKind.Stay
        && GuestWritableUntil is { } guestEnd && now >= guestEnd;

    /// <summary>Écrit un message au nom d'un côté de la conversation.</summary>
    /// <param name="reservationReference">
    /// Support voyageur uniquement : « je vous écris à propos de cette
    /// réservation ». Son appartenance au voyageur est vérifiée avant.
    /// </param>
    public Message Post(
        ConversationSide side, Guid authorId, string? text, Guid clientMessageId, string? reservationReference, DateTimeOffset now)
    {
        if (side != RequesterSide && side != TeamSide)
        {
            throw new ArgumentException($"Le côté {side} ne participe pas à cette conversation.", nameof(side));
        }
        if (reservationReference is not null && (Kind != ConversationKind.GuestSupport || side != ConversationSide.Guest))
        {
            throw new RuleException(RuleCode.InvalidRequest, "Une réservation ne se cite que dans un message au support.");
        }
        if (!CanWrite(now))
        {
            throw new RuleException(RuleCode.ConversationClosed, IsCancelled
                ? "Cette réservation est annulée : la conversation reste lisible, mais fermée."
                : $"Cette conversation est fermée {DaysAfterCheckOut} jours après le départ. Écrivez au support ATOO si besoin.");
        }
        if (IsGuestClosed(side, now))
        {
            // L'historique reste lisible ; seul l'envoi est refusé.
            throw new RuleException(RuleCode.ConversationClosed,
                "Votre séjour est terminé : vous ne pouvez plus écrire à l'hôtel. Écrivez au support ATOO si besoin.");
        }

        var cleanText = MessageRules.Clean(text);
        var message = Message.Create(Id, side, authorId, cleanText, clientMessageId, reservationReference, now);

        LastMessageAt = now;
        LastMessageSide = side;
        if (side == RequesterSide)
        {
            TeamHandledAt = null; // nouveau message du demandeur : de nouveau « à traiter »
        }
        LastMessagePreview = MessageRules.Preview(cleanText);
        return message;
    }

    /// <summary>
    /// « J'ai lu jusqu'ici. » Ne recule jamais : lire un vieux message sur un
    /// second appareil n'efface pas ce qui a déjà été lu.
    /// </summary>
    /// <returns>Vrai si le repère a avancé (à annoncer à l'autre côté).</returns>
    public bool MarkRead(ConversationSide side, Message message)
    {
        if (message.ConversationId != Id)
        {
            throw new ArgumentException("Ce message appartient à une autre conversation.", nameof(message));
        }

        if (side == RequesterSide && message.Number > RequesterReadUpTo)
        {
            RequesterReadUpTo = message.Number;
            RequesterReadMessageId = message.Id;
            return true;
        }
        if (side == TeamSide && message.Number > TeamReadUpTo)
        {
            TeamReadUpTo = message.Number;
            TeamReadMessageId = message.Id;
            return true;
        }
        return false;
    }

    /// <summary>Jusqu'où ce côté a lu.</summary>
    public long ReadUpTo(ConversationSide side) => side == RequesterSide ? RequesterReadUpTo : TeamReadUpTo;

    /// <summary>Le dernier message lu par l'AUTRE côté (« Vu »).</summary>
    public Guid? ReadByOtherSide(ConversationSide side) => side == RequesterSide ? TeamReadMessageId : RequesterReadMessageId;
}
