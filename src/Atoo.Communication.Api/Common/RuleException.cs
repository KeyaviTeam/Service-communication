namespace Atoo.Communication.Api.Common;

/// <summary>
/// Règle métier enfreinte. Chaque code correspond à un <c>code</c> stable du
/// contrat (docs/contrat-appels.md §7, docs/contrat-messages.md §8), que les
/// applications lisent pour réagir (proposer un message, arrêter une sonnerie…).
/// </summary>
public enum RuleCode
{
    NoOneOnDuty,
    OutsideContactWindow,
    NoGuestLine,
    CallInProgress,
    TooManyCalls,
    CallAlreadyAnswered,
    CallNotRinging,
    CallNotAnswered,
    NotARingTarget,
    NotCallParticipant,
    DeviceNotAuthorized,
    DutyNotActive,
    CallbackNotAvailable,
    CallbackAlreadyClaimed,
    InvalidLineSettings,

    /// <summary>Requête mal formée (référence invalide, champ manquant…).</summary>
    InvalidRequest,

    // Introuvables : volontairement indistincts de « ce n'est pas à vous ».
    // Répondre « existe mais interdit » apprendrait à un curieux qu'un appel,
    // une ligne ou une réservation existe.
    StayNotFound,
    CallNotFound,
    LineNotFound,
    DeviceNotFound,

    /// <summary>Le service Réservation ne répond pas : réessayer plus tard.</summary>
    ReservationServiceUnavailable,

    // Messages.
    ConversationNotFound,
    ConversationClosed,
    MessageTooLong,
    MessageEmpty,
    TooManyMessages,

    /// <summary>Limite générale de requêtes par compte dépassée.</summary>
    TooManyRequests,
}

/// <summary>
/// Levée par le domaine quand une action est refusée par une règle métier.
/// La couche HTTP la traduit en réponse <c>problem+json</c> avec son code.
/// </summary>
public sealed class RuleException : Exception
{
    public RuleException(RuleCode code, string message) : base(message)
    {
        Code = code;
    }

    public RuleCode Code { get; }
}
