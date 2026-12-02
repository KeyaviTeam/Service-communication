using System.Diagnostics.Metrics;
using Atoo.Communication.Api.Messaging.Domain;

namespace Atoo.Communication.Api.Operations;

/// <summary>
/// Les chiffres métier du service : combien d'appels, combien de manqués,
/// combien de messages, et les pannes du service Réservation.
/// </summary>
/// <remarks>
/// <para>
/// Des compteurs seulement, sans identifiant de personne, d'hôtel ou de
/// réservation : une métrique sert à voir une tendance, pas à suivre
/// quelqu'un. (Et un identifiant par valeur ferait exploser le stockage.)
/// </para>
/// <para>
/// Les chiffres techniques (requêtes HTTP, durées, connexions temps réel,
/// refus pour trop de requêtes) sont déjà publiés par ASP.NET Core lui-même.
/// </para>
/// </remarks>
public sealed class CommunicationMetrics
{
    public const string MeterName = "Atoo.Communication";

    private readonly Counter<long> _callsStarted;
    private readonly Counter<long> _callsAnswered;
    private readonly Counter<long> _callsMissed;
    private readonly Counter<long> _messagesSent;
    private readonly Counter<long> _reservationServiceFailures;

    public CommunicationMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(MeterName);
        _callsStarted = meter.CreateCounter<long>("atoo.calls.started", "{call}", "Appels lancés par des voyageurs.");
        _callsAnswered = meter.CreateCounter<long>("atoo.calls.answered", "{call}", "Appels décrochés par un hôtel.");
        _callsMissed = meter.CreateCounter<long>("atoo.calls.missed", "{call}", "Appels restés sans réponse (rappel à faire).");
        _messagesSent = meter.CreateCounter<long>("atoo.messages.sent", "{message}", "Messages enregistrés, par type de conversation et côté auteur.");
        _reservationServiceFailures = meter.CreateCounter<long>(
            "atoo.reservation_service.failures", "{failure}", "Réponses manquantes ou inexploitables du service Réservation.");
    }

    public void CallStarted() => _callsStarted.Add(1);

    public void CallAnswered() => _callsAnswered.Add(1);

    public void CallMissed() => _callsMissed.Add(1);

    public void MessageSent(ConversationKind kind, ConversationSide author) =>
        _messagesSent.Add(1,
            new KeyValuePair<string, object?>("kind", kind.ToString()),
            new KeyValuePair<string, object?>("side", author.ToString()));

    public void ReservationServiceFailed() => _reservationServiceFailures.Add(1);
}
