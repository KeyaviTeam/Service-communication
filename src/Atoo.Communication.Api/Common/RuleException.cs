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

    /// <summary>Le voyageur de cette réservation n'a pas de compte Atoo : on l'appelle par le téléphone.</summary>
    GuestWithoutApp,
    InvalidLineSettings,

    /// <summary>Réglage du réceptionniste virtuel incohérent (plage incomplète, mode inconnu, fiche trop longue).</summary>
    InvalidReceptionistSettings,

    /// <summary>Requête mal formée (référence invalide, champ manquant…).</summary>
    InvalidRequest,

    // Introuvables : volontairement indistincts de « ce n'est pas à vous ».
    // Répondre « existe mais interdit » apprendrait à un curieux qu'un appel,
    // une ligne ou une réservation existe.
    StayNotFound,
    CallNotFound,
    LineNotFound,
    DeviceNotFound,

    // Messages.
    ConversationNotFound,
    ConversationClosed,
    MessageTooLong,
    MessageEmpty,
    TooManyMessages,

    /// <summary>Limite générale de requêtes dépassée (même code que les autres services).</summary>
    ApiRateLimitExceeded,
}

/// <summary>
/// Levée par le domaine quand une action est refusée par une règle métier.
/// La couche HTTP la traduit en réponse au format commun, avec son code.
/// </summary>
public sealed class RuleException : Exception
{
    public RuleException(RuleCode code, string message) : base(message)
    {
        Code = code;
    }

    public RuleCode Code { get; }
}
