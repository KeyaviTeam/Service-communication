using Atoo.Communication.Api.Calls.Application;

namespace Atoo.Communication.Api.Common;

/// <summary>Contrôles d'entrée partagés par les routes des appels et des messages.</summary>
internal static class RequestGuards
{
    /// <summary>
    /// Une référence hors format (autre chose que lettres, chiffres, « - » et
    /// « _ ») est refusée avant toute lecture de la base.
    /// </summary>
    public static string ValidReference(string reference) =>
        StayReference.IsValid(reference)
            ? reference
            : throw new RuleException(RuleCode.InvalidRequest, "Référence de réservation invalide.");
}
