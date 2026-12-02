namespace Atoo.Communication.Api.Messaging.Domain;

/// <summary>
/// Un message. Il ne se modifie ni ne se supprime : en cas de litige, ce qui
/// a été écrit fait foi.
/// </summary>
public sealed class Message
{
    private Message()
    {
    }

    public Guid Id { get; private set; }
    public Guid ConversationId { get; private set; }

    /// <summary>
    /// Ordre d'arrivée, attribué par la base. Sert à trier, à paginer et à
    /// dire « lu jusqu'ici » sans dépendre de l'horloge d'un serveur.
    /// (« internal set » : seuls la base et les tests du domaine le fixent.)
    /// </summary>
    public long Number { get; internal set; }

    /// <summary>Au nom de qui le message est écrit (voyageur, hôtel, ATOO).</summary>
    public ConversationSide AuthorSide { get; private set; }

    /// <summary>
    /// Qui l'a écrit vraiment (traçabilité). Jamais montré à l'autre côté :
    /// le voyageur écrit à « la réception », pas à un employé.
    /// </summary>
    public Guid AuthorId { get; private set; }

    public string Text { get; private set; } = string.Empty;

    /// <summary>
    /// Identifiant choisi par l'application. Le même message renvoyé faute de
    /// réponse (réseau coupé) n'est enregistré qu'une fois.
    /// </summary>
    public Guid ClientMessageId { get; private set; }

    /// <summary>Réservation citée dans un message au support, le cas échéant.</summary>
    public string? ReservationReference { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    internal static Message Create(
        Guid conversationId, ConversationSide side, Guid authorId, string text, Guid clientMessageId,
        string? reservationReference, DateTimeOffset now)
    {
        if (clientMessageId == Guid.Empty)
        {
            throw new RuleException(RuleCode.InvalidRequest, "Identifiant de message (clientMessageId) manquant.");
        }

        return new Message
        {
            Id = Guid.CreateVersion7(now),
            ConversationId = conversationId,
            AuthorSide = side,
            AuthorId = authorId,
            Text = text,
            ClientMessageId = clientMessageId,
            ReservationReference = reservationReference,
            CreatedAt = now,
        };
    }
}

/// <summary>Règles d'écriture, communes à toutes les conversations.</summary>
public static class MessageRules
{
    public const int MaxLength = 2000;
    public const int PreviewLength = 80;

    /// <summary>Au-delà, on suspecte un robot ou une erreur d'application.</summary>
    public const int MaxPerMinute = 20;

    /// <summary>Texte nettoyé des espaces en bord, et validé.</summary>
    public static string Clean(string? text)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new RuleException(RuleCode.MessageEmpty, "Le message est vide.");
        }
        if (trimmed.Length > MaxLength)
        {
            throw new RuleException(RuleCode.MessageTooLong, $"Un message fait au plus {MaxLength} caractères.");
        }
        return trimmed;
    }

    /// <summary>Début du message sur une ligne, pour les listes et les notifications.</summary>
    public static string Preview(string text)
    {
        var oneLine = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return oneLine.Length <= PreviewLength ? oneLine : string.Concat(oneLine.AsSpan(0, PreviewLength - 1), "…");
    }

    /// <param name="sentLastMinute">Messages envoyés par cet auteur dans la dernière minute.</param>
    public static void EnsureCanPost(int sentLastMinute)
    {
        if (sentLastMinute >= MaxPerMinute)
        {
            throw new RuleException(RuleCode.TooManyMessages, "Trop de messages d'un coup : patientez quelques secondes.");
        }
    }
}
