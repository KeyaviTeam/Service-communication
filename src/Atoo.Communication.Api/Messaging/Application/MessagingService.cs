using System.Linq.Expressions;
using Atoo.Communication.Api.Calls.Application;
using Atoo.Communication.Api.Messaging.Api;
using Atoo.Communication.Api.Messaging.Domain;
using Atoo.Communication.Api.Messaging.Realtime;
using Atoo.Communication.Api.Operations;
using Atoo.Communication.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Atoo.Communication.Api.Messaging.Application;

/// <summary>
/// Les conversations, pour les trois côtés. Chaque action part de QUI agit
/// (<see cref="Participant"/>, lu dans le jeton) : c'est la conversation
/// elle-même qui dit de quel côté il est, ou qu'il n'a rien à y faire.
/// </summary>
public sealed class MessagingService(
    CommunicationDbContext db,
    IStayDirectory stays,
    IMessageNotifier notifier,
    IMessagePush push,
    TimeProvider clock,
    CommunicationMetrics metrics)
{
    public const int PageSize = 50;
    public const int ListLimit = 100;

    // ------------------------------------------------ Ouvrir une conversation

    /// <summary>
    /// La conversation d'un séjour, créée à la première ouverture, pour le
    /// seul voyageur de la réservation (d'après la copie locale des séjours).
    /// </summary>
    public async Task<ConversationView> OpenStayAsync(Guid guestId, string reference, CancellationToken cancellationToken)
    {
        var stay = await stays.FindForGuestAsync(guestId, reference, cancellationToken)
            ?? throw new RuleException(RuleCode.StayNotFound, "Réservation introuvable.");

        var conversation = await ConflictRetry.RunAsync(db, async () =>
        {
            var existing = await db.Conversations.SingleOrDefaultAsync(
                c => c.Kind == ConversationKind.Stay && c.ReservationReference == stay.Reference, cancellationToken);
            if (existing is null)
            {
                return await CreateAsync(
                    Conversation.ForStay(stay, guestId, clock.GetUtcNow()),
                    c => c.Kind == ConversationKind.Stay && c.ReservationReference == stay.Reference,
                    cancellationToken);
            }

            // Ne devrait pas arriver (la copie des séjours vient de dire que
            // le séjour est à lui) : dans le doute, on ne montre rien.
            if (existing.GuestId != guestId)
            {
                throw new RuleException(RuleCode.StayNotFound, "Réservation introuvable.");
            }

            // Dates modifiées, annulation : la conversation suit la réservation.
            existing.Refresh(stay);
            await db.SaveChangesAsync(cancellationToken);
            return existing;
        });

        return await ViewAsync(conversation, ConversationSide.Guest, cancellationToken);
    }

    public async Task<ConversationView> OpenGuestSupportAsync(Guid guestId, CancellationToken cancellationToken)
    {
        var conversation = await db.Conversations.SingleOrDefaultAsync(
                c => c.Kind == ConversationKind.GuestSupport && c.GuestId == guestId, cancellationToken)
            ?? await CreateAsync(
                Conversation.ForGuestSupport(guestId, clock.GetUtcNow()),
                c => c.Kind == ConversationKind.GuestSupport && c.GuestId == guestId,
                cancellationToken);
        return await ViewAsync(conversation, ConversationSide.Guest, cancellationToken);
    }

    public async Task<ConversationView> OpenHotelSupportAsync(Guid hotelId, CancellationToken cancellationToken)
    {
        var conversation = await db.Conversations.SingleOrDefaultAsync(
                c => c.Kind == ConversationKind.HotelSupport && c.EstablishmentId == hotelId, cancellationToken)
            ?? await CreateAsync(
                Conversation.ForHotelSupport(hotelId, clock.GetUtcNow()),
                c => c.Kind == ConversationKind.HotelSupport && c.EstablishmentId == hotelId,
                cancellationToken);
        return await ViewAsync(conversation, ConversationSide.Hotel, cancellationToken);
    }

    /// <summary>Une conversation dont on est l'un des côtés (lien d'une notification, par exemple).</summary>
    public async Task<ConversationView> GetAsync(Participant participant, Guid conversationId, CancellationToken cancellationToken)
    {
        var (conversation, side) = await LoadAsync(participant, conversationId, tracked: false, cancellationToken);
        return await ViewAsync(conversation, side, cancellationToken);
    }

    // ------------------------------------------------------------ Listes

    /// <summary>Les conversations d'un voyageur : ses séjours et le support.</summary>
    public Task<List<ConversationView>> ListForGuestAsync(Guid guestId, CancellationToken cancellationToken) =>
        ListAsync(
            db.Conversations.Where(c => c.GuestId == guestId
                && (c.Kind == ConversationKind.Stay || c.Kind == ConversationKind.GuestSupport)
                && c.LastMessageAt != null),
            ConversationSide.Guest, viewerIsRequester: true, toHandleFirst: false, cancellationToken);

    /// <summary>Boîte de réception d'un hôtel : les conversations de séjour, « à traiter » d'abord.</summary>
    public Task<List<ConversationView>> ListForHotelAsync(Guid hotelId, bool toHandleOnly, CancellationToken cancellationToken)
    {
        var query = db.Conversations.Where(c => c.Kind == ConversationKind.Stay && c.EstablishmentId == hotelId && c.LastMessageAt != null);
        if (toHandleOnly)
        {
            query = query.Where(c => c.LastMessageSide == ConversationSide.Guest
                && c.TeamHandledAt == null);
        }
        return ListAsync(query, ConversationSide.Hotel, viewerIsRequester: false, toHandleFirst: true, cancellationToken);
    }

    /// <summary>File du support ATOO : voyageurs, hôtels, ou les deux.</summary>
    public Task<List<ConversationView>> ListForSupportAsync(ConversationKind? kind, bool toHandleOnly, CancellationToken cancellationToken)
    {
        var query = db.Conversations.Where(c =>
            (c.Kind == ConversationKind.GuestSupport || c.Kind == ConversationKind.HotelSupport) && c.LastMessageAt != null);
        if (kind is not null)
        {
            query = query.Where(c => c.Kind == kind);
        }
        if (toHandleOnly)
        {
            query = query.Where(c => c.LastMessageSide != ConversationSide.Atoo
                && c.TeamHandledAt == null);
        }
        return ListAsync(query, ConversationSide.Atoo, viewerIsRequester: false, toHandleFirst: true, cancellationToken);
    }

    // ---------------------------------------------------------- Messages

    /// <summary>Une page de messages, du plus récent au plus ancien, avant <paramref name="beforeMessageId"/> s'il est donné.</summary>
    public async Task<MessagePageView> PageAsync(
        Participant participant, Guid conversationId, Guid? beforeMessageId, CancellationToken cancellationToken)
    {
        var (_, side) = await LoadAsync(participant, conversationId, tracked: false, cancellationToken);

        var query = db.Messages.AsNoTracking().Where(m => m.ConversationId == conversationId);
        if (beforeMessageId is { } before)
        {
            var cursor = await db.Messages.Where(m => m.Id == before && m.ConversationId == conversationId)
                .Select(m => (long?)m.Number)
                .SingleOrDefaultAsync(cancellationToken)
                ?? throw new RuleException(RuleCode.InvalidRequest, "Message de départ introuvable dans cette conversation.");
            query = query.Where(m => m.Number < cursor);
        }

        // Un de plus que la page : s'il existe, il y a une page suivante.
        var messages = await query.OrderByDescending(m => m.Number).Take(PageSize + 1).ToListAsync(cancellationToken);
        return new MessagePageView(
            [.. messages.Take(PageSize).Select(m => MessageView.For(m, side))],
            HasMore: messages.Count > PageSize);
    }

    public async Task<PostedMessageView> PostAsync(
        Participant participant, Guid conversationId, PostMessageRequest request, CancellationToken cancellationToken)
    {
        if (request.ReservationReference is { } reference)
        {
            await EnsureGuestOwnsAsync(participant, reference, cancellationToken);
        }

        var (conversation, side, message, created) = await ConflictRetry.RunAsync(db, async () =>
        {
            var (conversation, side) = await LoadAsync(participant, conversationId, tracked: true, cancellationToken);

            // Renvoi d'un message déjà reçu (réseau coupé avant la réponse) :
            // on renvoie l'original, sans doublon ni nouvelle notification.
            var already = await FindSentAsync(conversationId, participant.Id, request.ClientMessageId, cancellationToken);
            if (already is not null)
            {
                return (conversation, side, already, false);
            }

            if (side == ConversationSide.Guest && conversation.Kind == ConversationKind.Stay)
            {
                // Le voyageur écrit à son hôtel : on relit le séjour juste avant
                // (départ, heure de départ passée, prolongation) plutôt que de se
                // fier à la dernière ouverture de l'écran. Un séjour qui n'est
                // plus le sien répond « introuvable », comme partout ailleurs.
                var stay = await stays.FindForGuestAsync(participant.Id, conversation.ReservationReference!, cancellationToken)
                    ?? throw new RuleException(RuleCode.ConversationNotFound, "Conversation introuvable.");
                conversation.Refresh(stay);
            }

            var now = clock.GetUtcNow();
            var oneMinuteAgo = now.AddMinutes(-1);
            MessageRules.EnsureCanPost(await db.Messages.CountAsync(
                m => m.AuthorId == participant.Id && m.CreatedAt >= oneMinuteAgo, cancellationToken));

            var message = conversation.Post(side, participant.Id, request.Text, request.ClientMessageId, request.ReservationReference, now);
            db.Messages.Add(message);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException error) when (IsUniqueViolation(error, "ux_message_client_message_id"))
            {
                // Le même message, arrivé deux fois au même instant : la base
                // n'en a gardé qu'un. On renvoie celui-là.
                db.ChangeTracker.Clear();
                var original = await FindSentAsync(conversationId, participant.Id, request.ClientMessageId, cancellationToken);
                return (conversation, side, original!, false);
            }
            return (conversation, side, message, true);
        });

        if (created)
        {
            metrics.MessageSent(conversation.Kind, side);
            await notifier.ReceivedAsync(conversation, message);
            var recipient = side == conversation.RequesterSide ? conversation.TeamSide : conversation.RequesterSide;
            await push.PublishAsync(new MessagePushEvent(
                conversation.Id, message.Id, conversation.Kind, recipient,
                conversation.GuestId, conversation.EstablishmentId, MessageRules.Preview(message.Text),
                conversation.GuestName, conversation.ReservationReference), cancellationToken);
        }
        return new PostedMessageView(MessageView.For(message, side), created);
    }

    public async Task<ConversationView> MarkReadAsync(Participant participant, Guid conversationId, Guid messageId, CancellationToken cancellationToken)
    {
        var (conversation, side, advanced) = await ConflictRetry.RunAsync(db, async () =>
        {
            var (conversation, side) = await LoadAsync(participant, conversationId, tracked: true, cancellationToken);
            var message = await db.Messages.AsNoTracking()
                .SingleOrDefaultAsync(m => m.Id == messageId && m.ConversationId == conversationId, cancellationToken)
                ?? throw new RuleException(RuleCode.InvalidRequest, "Ce message n'est pas dans cette conversation.");

            var advanced = conversation.MarkRead(side, message);
            if (advanced)
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            return (conversation, side, advanced);
        });

        if (advanced)
        {
            await notifier.ReadAsync(conversation, side, messageId);
        }
        return await ViewAsync(conversation, side, cancellationToken);
    }

    /// <summary>
    /// « Traité » sans répondre : la conversation sort des « à traiter » jusqu'au
    /// prochain message du demandeur. Déjà traitée : rien ne change.
    /// </summary>
    public async Task<ConversationView> MarkHandledAsync(Participant participant, Guid conversationId, CancellationToken cancellationToken)
    {
        var (conversation, side) = await ConflictRetry.RunAsync(db, async () =>
        {
            var (conversation, side) = await LoadAsync(participant, conversationId, tracked: true, cancellationToken);
            if (conversation.MarkHandled(side, clock.GetUtcNow()))
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            return (conversation, side);
        });
        return await ViewAsync(conversation, side, cancellationToken);
    }

    // ------------------------------------------------------------ Outils

    /// <summary>
    /// La conversation, et le côté du participant. Une conversation où il n'a
    /// pas de place répond « introuvable » : on ne confirme pas qu'elle existe.
    /// </summary>
    private async Task<(Conversation Conversation, ConversationSide Side)> LoadAsync(
        Participant participant, Guid conversationId, bool tracked, CancellationToken cancellationToken)
    {
        var query = tracked ? db.Conversations : db.Conversations.AsNoTracking();
        var conversation = await query.SingleOrDefaultAsync(c => c.Id == conversationId, cancellationToken);
        return conversation?.SideOf(participant) is { } side
            ? (conversation, side)
            : throw new RuleException(RuleCode.ConversationNotFound, "Conversation introuvable.");
    }

    /// <summary>
    /// Crée une conversation. Si une autre requête l'a créée au même instant
    /// (deux téléphones), la base refuse la seconde : on relit la première.
    /// </summary>
    private async Task<Conversation> CreateAsync(
        Conversation conversation, Expression<Func<Conversation, bool>> sameSubject, CancellationToken cancellationToken)
    {
        db.Conversations.Add(conversation);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return conversation;
        }
        catch (DbUpdateException error) when (IsUniqueViolation(error, prefix: "ux_conversation_"))
        {
            db.ChangeTracker.Clear();
            return await db.Conversations.SingleAsync(sameSubject, cancellationToken);
        }
    }

    /// <summary>Le voyageur ne cite au support qu'une réservation qui est la sienne.</summary>
    private async Task EnsureGuestOwnsAsync(Participant participant, string reference, CancellationToken cancellationToken)
    {
        if (participant.Kind != ParticipantKind.Guest || !StayReference.IsValid(reference))
        {
            throw new RuleException(RuleCode.InvalidRequest, "Référence de réservation invalide.");
        }
        _ = await stays.FindForGuestAsync(participant.Id, reference, cancellationToken)
            ?? throw new RuleException(RuleCode.StayNotFound, "Réservation introuvable.");
    }

    private Task<Message?> FindSentAsync(Guid conversationId, Guid authorId, Guid clientMessageId, CancellationToken cancellationToken) =>
        db.Messages.AsNoTracking().SingleOrDefaultAsync(
            m => m.ConversationId == conversationId && m.AuthorId == authorId && m.ClientMessageId == clientMessageId,
            cancellationToken);

    private async Task<ConversationView> ViewAsync(Conversation conversation, ConversationSide side, CancellationToken cancellationToken)
    {
        var readUpTo = conversation.ReadUpTo(side);
        var unread = await db.Messages.CountAsync(
            m => m.ConversationId == conversation.Id && m.AuthorSide != side && m.Number > readUpTo, cancellationToken);
        return ConversationView.For(conversation, side, unread, clock.GetUtcNow());
    }

    /// <summary>Liste avec, pour chaque conversation, les messages de l'autre côté non lus.</summary>
    /// <param name="viewerIsRequester">Le lecteur est-il le demandeur (son repère de lecture est alors celui du demandeur) ?</param>
    private async Task<List<ConversationView>> ListAsync(
        IQueryable<Conversation> query, ConversationSide viewer, bool viewerIsRequester, bool toHandleFirst, CancellationToken cancellationToken)
    {
        var ordered = toHandleFirst
            ? query.OrderByDescending(c => c.LastMessageSide != viewer
                    && c.TeamHandledAt == null).ThenByDescending(c => c.LastMessageAt)
            : query.OrderByDescending(c => c.LastMessageAt);

        var rows = await ordered.Take(ListLimit)
            .Select(c => new
            {
                Conversation = c,
                Unread = db.Messages.Count(m => m.ConversationId == c.Id && m.AuthorSide != viewer
                    && m.Number > (viewerIsRequester ? c.RequesterReadUpTo : c.TeamReadUpTo)),
            })
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var now = clock.GetUtcNow();
        return [.. rows.Select(r => ConversationView.For(r.Conversation, viewer, r.Unread, now))];
    }

    private static bool IsUniqueViolation(DbUpdateException error, string? name = null, string? prefix = null) =>
        error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres
        && (name is null || postgres.ConstraintName == name)
        && (prefix is null || postgres.ConstraintName?.StartsWith(prefix, StringComparison.Ordinal) == true);
}
