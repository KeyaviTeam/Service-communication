using System.Text.Json;
using System.Text.RegularExpressions;

namespace Atoo.Communication.Api.Events;

/// <summary>
/// Message inutilisable tel quel (JSON invalide, champ absent, valeur hors
/// bornes, version inconnue) : le redonner ne changerait rien. Il part tout
/// de suite dans la file d'erreur (<c>.dlq</c>), où l'équipe l'examine.
/// </summary>
/// <remarks>Le message d'erreur ne contient jamais le contenu du message (données personnelles).</remarks>
public sealed class InvalidMessageException(string reason, Exception? inner = null) : Exception(reason, inner);

/// <summary>L'enveloppe commune des messages d'Atoo (atoo-contracts, <c>envelope.schema.json</c>).</summary>
public sealed partial record MessageEnvelope(
    Guid MessageId, string Type, int Version, DateTimeOffset OccurredAt, string Producer, string CorrelationId, JsonElement Data)
{
    /// <summary>
    /// Bien plus que le plus gros message attendu (une arrivée fait
    /// environ 1 Ko) : au-delà, c'est une erreur ou une tentative de saturer
    /// le service.
    /// </summary>
    public const int MaxBodyBytes = 64 * 1024;

    /// <summary>Lit l'enveloppe ; lève <see cref="InvalidMessageException"/> si elle est inutilisable.</summary>
    public static MessageEnvelope Parse(ReadOnlyMemory<byte> body)
    {
        if (body.Length is 0 or > MaxBodyBytes)
        {
            throw new InvalidMessageException($"Corps vide ou trop gros ({body.Length} octets).");
        }

        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(body);
            root = document.RootElement.Clone();
        }
        catch (JsonException error)
        {
            throw new InvalidMessageException("Corps qui n'est pas du JSON.", error);
        }
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidMessageException("Enveloppe qui n'est pas un objet JSON.");
        }

        var messageId = Read(root, "messageId", JsonValueKind.String) is { } id && Guid.TryParse(id.GetString(), out var parsed) && parsed != Guid.Empty
            ? parsed
            : throw new InvalidMessageException("messageId absent ou qui n'est pas un UUID.");
        var type = Read(root, "type", JsonValueKind.String)?.GetString() is { Length: > 0 and <= 100 } t
            ? t
            : throw new InvalidMessageException("type absent.");
        var version = Read(root, "version", JsonValueKind.Number) is { } v && v.TryGetInt32(out var number) && number >= 1
            ? number
            : throw new InvalidMessageException("version absente.");
        var occurredAt = Read(root, "occurredAt", JsonValueKind.String) is { } o && o.TryGetDateTimeOffset(out var instant)
            ? instant
            : throw new InvalidMessageException("occurredAt absent.");
        var producer = Read(root, "producer", JsonValueKind.String)?.GetString() is { Length: > 0 and <= 100 } p
            ? p
            : throw new InvalidMessageException("producer absent.");
        var data = Read(root, "data", JsonValueKind.Object)
            ?? throw new InvalidMessageException("data absent.");

        // L'identifiant de trace finit dans les journaux : même règle que
        // l'en-tête X-Trace-Id. Douteux, il est remplacé plutôt que de
        // bloquer un message pour une question de journal.
        var correlation = Read(root, "correlationId", JsonValueKind.String)?.GetString();
        var correlationId = correlation is not null && CorrelationPattern().IsMatch(correlation) ? correlation : Guid.NewGuid().ToString();

        return new MessageEnvelope(messageId, type, version, occurredAt, producer, correlationId, data);
    }

    private static JsonElement? Read(JsonElement root, string name, JsonValueKind kind) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == kind ? value : null;

    /// <summary>Format du contrat (<c>envelope.schema.json</c>).</summary>
    [GeneratedRegex("^[A-Za-z0-9._:-]{1,100}$")]
    private static partial Regex CorrelationPattern();
}
