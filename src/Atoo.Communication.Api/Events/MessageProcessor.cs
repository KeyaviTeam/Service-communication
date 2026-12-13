using Atoo.Communication.Api.Persistence;
using Atoo.Communication.Api.Staff;
using Atoo.Communication.Api.Stays;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Communication.Api.Events;

/// <summary>Ce que le traitement d'un message a donné (pour les journaux et les métriques).</summary>
public enum MessageOutcome
{
    /// <summary>Enregistré.</summary>
    Processed,

    /// <summary>Déjà traité : ce message était un renvoi.</summary>
    Duplicate,

    /// <summary>Type que ce service ne traite pas : confirmé sans rien faire.</summary>
    Ignored,
}

/// <summary>
/// Traite UN message, quelle que soit la file d'où il vient : lecture de
/// l'enveloppe, choix du traitement, et protection contre les doublons.
/// </summary>
/// <remarks>
/// <para>
/// <b>Exactement une fois.</b> RabbitMQ livre un message <i>au moins</i>
/// une fois. On note son identifiant dans <c>processed_messages</c> DANS LA
/// MÊME TRANSACTION que le traitement : soit les deux sont enregistrés, soit
/// aucun. Un renvoi trouve la note et ne refait rien.
/// </para>
/// <para>
/// <b>Erreurs.</b> <see cref="InvalidMessageException"/> : inutilisable, file
/// d'erreur. Toute autre erreur (base indisponible, écriture concurrente) :
/// passagère, remise en file.
/// </para>
/// </remarks>
public sealed class MessageProcessor(CommunicationDbContext db, StaffAccessService staff, StayEventService stays)
{
    /// <summary>Les types traités, leur version, et ce qu'on en fait.</summary>
    private Dictionary<string, (int Version, Func<MessageEnvelope, CancellationToken, Task> Handle)> Handlers => new(StringComparer.Ordinal)
    {
        ["staff.access.updated"] = (1, (m, ct) => Checked(() => staff.ApplyAsync(MessageData.Read<StaffAccessUpdatedV1>(m).ToFact(), ct))),
        ["reservation.confirmed"] = (1, (m, ct) => Checked(() => stays.ApplyAsync(MessageData.Read<ReservationConfirmedV1>(m).ToFact(m), ct))),
        ["stay.checked_in"] = (1, (m, ct) => Checked(() => stays.ApplyAsync(MessageData.Read<StayCheckedInV1>(m).ToFact(), ct))),
        ["stay.checked_out"] = (1, (m, ct) => Checked(() => stays.ApplyAsync(MessageData.Read<StayCheckedOutV1>(m).ToFact(), ct))),
        ["stay.departure_passed"] = (1, (m, ct) => Checked(() => stays.ApplyAsync(MessageData.Read<StayDeparturePassedV1>(m).ToFact(), ct))),
        ["stay.extended"] = (1, (m, ct) => Checked(() => stays.ApplyAsync(MessageData.Read<StayExtendedV1>(m).ToFact(), ct))),
        ["reservation.cancelled"] = (1, (m, ct) => Checked(() => stays.ApplyAsync(MessageData.Read<ReservationCancelledV1>(m).ToFact(), ct))),
        ["reservation.rejected"] = (1, (m, ct) => Checked(() => stays.ApplyAsync(MessageData.Read<ReservationEndedV1>(m).ToFact(m), ct))),
        ["reservation.expired"] = (1, (m, ct) => Checked(() => stays.ApplyAsync(MessageData.Read<ReservationEndedV1>(m).ToFact(m), ct))),
    };

    /// <summary>Un contenu refusé par les vérifications (<see cref="ArgumentException"/>) rend le message inutilisable : file d'erreur.</summary>
    private static async Task Checked(Func<Task> handle)
    {
        try
        {
            await handle();
        }
        catch (ArgumentException invalid)
        {
            throw new InvalidMessageException(invalid.Message, invalid);
        }
    }

    public async Task<MessageOutcome> ProcessAsync(MessageEnvelope envelope, CancellationToken ct)
    {
        if (!Handlers.TryGetValue(envelope.Type, out var handler))
        {
            // Une file peut recevoir un type que ce code ne connaît pas encore.
            return MessageOutcome.Ignored;
        }
        if (envelope.Version != handler.Version)
        {
            throw new InvalidMessageException($"Version {envelope.Version} de {envelope.Type} non prise en charge.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var firstTime = await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO processed_messages (message_id, handler, processed_at) VALUES ({envelope.MessageId}, {envelope.Type}, now()) ON CONFLICT DO NOTHING",
            ct);
        if (firstTime == 0)
        {
            return MessageOutcome.Duplicate;
        }

        await handler.Handle(envelope, ct);
        await transaction.CommitAsync(ct);
        return MessageOutcome.Processed;
    }
}
