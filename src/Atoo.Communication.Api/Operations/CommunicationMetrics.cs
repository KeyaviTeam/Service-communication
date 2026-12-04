using System.Diagnostics.Metrics;
using Atoo.Communication.Api.Messaging.Domain;

namespace Atoo.Communication.Api.Operations;

/// <summary>
/// Les chiffres métier du service : combien d'appels, combien de manqués,
/// combien de messages, les messages RabbitMQ reçus et les jetons refusés.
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
    private readonly Counter<long> _events;
    private readonly Counter<long> _tokensRejected;

    public CommunicationMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(MeterName);
        _callsStarted = meter.CreateCounter<long>("atoo.calls.started", "{call}", "Appels lancés par des voyageurs.");
        _callsAnswered = meter.CreateCounter<long>("atoo.calls.answered", "{call}", "Appels décrochés par un hôtel.");
        _callsMissed = meter.CreateCounter<long>("atoo.calls.missed", "{call}", "Appels restés sans réponse (rappel à faire).");
        _messagesSent = meter.CreateCounter<long>("atoo.messages.sent", "{message}", "Messages enregistrés, par type de conversation et côté auteur.");
        _events = meter.CreateCounter<long>(
            "atoo.communication.events", "{message}", "Messages RabbitMQ reçus, par type et par issue (processed, duplicate, ignored, rejected, retried).");
        _tokensRejected = meter.CreateCounter<long>(
            "atoo.communication.tokens.rejected", "{token}", "Jetons refusés (signature, émetteur, dates, application ou rôle non admis).");
    }

    public void CallStarted() => _callsStarted.Add(1);

    public void CallAnswered() => _callsAnswered.Add(1);

    public void CallMissed() => _callsMissed.Add(1);

    public void MessageSent(ConversationKind kind, ConversationSide author) =>
        _messagesSent.Add(1,
            new KeyValuePair<string, object?>("kind", kind.ToString()),
            new KeyValuePair<string, object?>("side", author.ToString()));


    /// <summary>Un message RabbitMQ traité (ou refusé) ; le type de message, jamais son contenu.</summary>
    public void MessageHandled(string type, string outcome) =>
        _events.Add(1, new KeyValuePair<string, object?>("type", type), new KeyValuePair<string, object?>("outcome", outcome));

    public void TokenRejected() => _tokensRejected.Add(1);
}
