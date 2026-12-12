namespace Atoo.Communication.Api.Calls.Domain;

/// <summary>Quand le réceptionniste virtuel prend les appels d'un hôtel.</summary>
public enum ReceptionistMode
{
    /// <summary>
    /// Seulement quand personne ne décroche : après la ligne d'entrée puis la
    /// ligne de secours, ou d'emblée si personne n'est de service.
    /// </summary>
    WhenNoAnswer,

    /// <summary>
    /// À la place de l'équipe : personne ne sonne, il prend l'appel tout de
    /// suite. Pendant une plage horaire (la nuit, par exemple), ou tout le
    /// temps si aucune plage n'est donnée (« Maintenant »).
    /// </summary>
    InsteadOfTeam,
}

/// <summary>
/// Réglage du réceptionniste virtuel (agent vocal IA) pour un hôtel. Une
/// seule ligne par hôtel ; sans ligne, il est désactivé.
/// </summary>
/// <remarks>
/// <para>
/// C'est une option de l'hôtel, désactivée par défaut : tant qu'un hôtel ne
/// l'a pas activée dans Business, ses appels suivent exactement le chemin
/// d'avant (sonnerie, secours, appel manqué).
/// </para>
/// <para>
/// Les règles (plage horaire qui passe minuit, réglages cohérents) sont ici
/// et seulement ici, comme pour <see cref="GuestCall"/>.
/// </para>
/// </remarks>
public sealed class VirtualReceptionist
{
    /// <summary>Longueur maximale des infos libres : de quoi décrire l'hôtel sans alourdir chaque appel.</summary>
    public const int NotesMaxLength = 2000;

    private VirtualReceptionist()
    {
        // Pour Entity Framework.
    }

    /// <summary>Identifiant public de l'hôtel : c'est aussi la clé.</summary>
    public Guid EstablishmentId { get; private set; }

    public bool Enabled { get; private set; }
    public ReceptionistMode Mode { get; private set; }

    /// <summary>
    /// Début de la plage « à la place de l'équipe », heure locale de l'hôtel.
    /// <c>null</c> avec <see cref="TeamOffUntil"/> : tout le temps.
    /// </summary>
    public TimeOnly? TeamOffFrom { get; private set; }

    /// <summary>Fin (exclue) de la plage. Peut être avant le début : la plage passe alors minuit.</summary>
    public TimeOnly? TeamOffUntil { get; private set; }

    /// <summary>
    /// « Infos pour le réceptionniste », écrites par l'hôtel : horaires du
    /// petit-déjeuner et de la réception, wifi, parking, accès, règles. Ces
    /// informations n'existent encore dans aucun autre service ; elles
    /// complètent la fiche lue dans Hébergement et la carte des services.
    /// </summary>
    public string Notes { get; private set; } = string.Empty;

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Employé qui a fait le dernier changement (identifiant public), pour l'historique.</summary>
    public Guid UpdatedBy { get; private set; }

    /// <summary>Jeton de concurrence (<c>xmin</c>) : deux gérants qui enregistrent en même temps ne s'écrasent pas.</summary>
    public uint Version { get; private set; }

    /// <summary>Réglage d'un hôtel qui n'a encore rien choisi : désactivé.</summary>
    public static VirtualReceptionist DisabledFor(Guid establishmentId, DateTimeOffset now) => new()
    {
        EstablishmentId = establishmentId,
        Enabled = false,
        Mode = ReceptionistMode.WhenNoAnswer,
        UpdatedAt = now,
    };

    /// <summary>Enregistre le réglage choisi dans Business, après vérification.</summary>
    /// <param name="from">Début de plage ; ignoré hors du mode « à la place de l'équipe ».</param>
    /// <param name="until">Fin de plage ; les deux sont donnés, ou aucun.</param>
    /// <param name="notes">Infos libres pour le réceptionniste ; espaces de début et de fin retirés.</param>
    public void Configure(bool enabled, ReceptionistMode mode, TimeOnly? from, TimeOnly? until, string? notes, Guid employeeId, DateTimeOffset now)
    {
        var cleanNotes = (notes ?? string.Empty).Trim();
        if (cleanNotes.Length > NotesMaxLength)
        {
            throw new RuleException(RuleCode.InvalidReceptionistSettings, $"Les infos pour le réceptionniste dépassent {NotesMaxLength} caractères.");
        }

        if (!Enum.IsDefined(mode))
        {
            throw new RuleException(RuleCode.InvalidReceptionistSettings, "Mode du réceptionniste inconnu.");
        }

        if (mode == ReceptionistMode.InsteadOfTeam)
        {
            if (from.HasValue != until.HasValue)
            {
                throw new RuleException(RuleCode.InvalidReceptionistSettings, "Donnez le début et la fin de la plage, ou aucun des deux.");
            }
            if (from.HasValue && from == until)
            {
                throw new RuleException(RuleCode.InvalidReceptionistSettings, "Le début et la fin de la plage doivent être différents.");
            }
        }
        else
        {
            // Une plage n'a de sens qu'« à la place de l'équipe » : on ne garde
            // pas une valeur qui ne servirait à rien et prêterait à confusion.
            from = null;
            until = null;
        }

        Enabled = enabled;
        Mode = mode;
        TeamOffFrom = from;
        TeamOffUntil = until;
        Notes = cleanNotes;
        UpdatedAt = now;
        UpdatedBy = employeeId;
    }

    /// <summary>
    /// Il prend l'appel tout de suite, sans faire sonner l'équipe : activé, en
    /// mode « à la place de l'équipe », et dans la plage (heure de l'hôtel).
    /// </summary>
    public bool ReplacesTeamAt(DateTimeOffset now, TimeZoneInfo hotelTimeZone)
    {
        if (!Enabled || Mode != ReceptionistMode.InsteadOfTeam)
        {
            return false;
        }
        if (TeamOffFrom is not { } from || TeamOffUntil is not { } until)
        {
            return true;
        }

        var local = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, hotelTimeZone).DateTime);
        return from < until
            ? local >= from && local < until
            // Plage qui passe minuit (22:00 → 07:00).
            : local >= from || local < until;
    }

    /// <summary>
    /// Il prend un appel que personne n'a décroché. Vrai dans les deux modes
    /// dès qu'il est activé : en dehors de sa plage, le mode « à la place de
    /// l'équipe » laisse sonner l'équipe, puis prend l'appel s'il n'est pas décroché.
    /// </summary>
    public bool TakesUnansweredCalls => Enabled;
}
