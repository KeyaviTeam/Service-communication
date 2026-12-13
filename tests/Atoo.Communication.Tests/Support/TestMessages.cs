using System.Text.Json;

namespace Atoo.Communication.Tests.Support;

/// <summary>
/// Messages des autres services, dans l'enveloppe commune d'atoo-contracts
/// (<c>envelope.schema.json</c>), tels qu'ils arrivent dans les files.
/// </summary>
public static class TestMessages
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Une enveloppe complète, en JSON.</summary>
    public static string Envelope(string type, object data, Guid? messageId = null, int version = 1, DateTimeOffset? occurredAt = null) =>
        JsonSerializer.Serialize(new
        {
            messageId = messageId ?? Guid.NewGuid(),
            type,
            version,
            occurredAt = occurredAt ?? DateTimeOffset.UtcNow,
            producer = "hebergement-service",
            correlationId = "trace-test",
            data,
        }, Json);

    /// <summary>Contenu de <c>staff.access.updated</c> v1 (atoo-contracts).</summary>
    public static object StaffAccess(
        Guid hotel, Guid subject, string[] permissions, bool owner = false, bool revoked = false, long revision = 1) =>
        new { establishmentId = hotel, subject, owner, permissions, revoked, revision };

    /// <summary>Contenu de <c>reservation.confirmed</c> v1 (atoo-contracts), avec les champs que ce service ne lit pas.</summary>
    public static object Confirmed(
        Guid reservation, string reference, Guid hotel, Guid? guest, DateOnly checkIn, DateOnly checkOut, string? name = "Mariam Koné") => new
    {
        reservationId = reservation, reference, establishmentId = hotel, origin = "APP", clientSubject = guest, mode = "SEJOUR",
        checkIn = checkIn.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        checkOut = checkOut.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        adults = 2, children = 0, items = Array.Empty<object>(), totalAmount = 150000, paidAmount = 150000, currency = "XOF",
        paymentMode = "ONLINE", confirmedAt = DateTimeOffset.UtcNow, autoConfirmed = false,
        contact = new { name, email = "contact@example.test", phone = "+2250700000000" },
        establishment = new { name = "Hôtel de test", email = "reception@hotel.test" },
    };

    /// <summary>Contenu de <c>stay.checked_in</c> v1.</summary>
    public static object CheckedIn(Guid reservation, string reference, Guid hotel, Guid? guest, DateOnly checkOut, params string[] rooms) => new
    {
        reservationId = reservation, reference, establishmentId = hotel, clientSubject = guest, checkedInAt = DateTimeOffset.UtcNow,
        checkOut = checkOut.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        rooms = rooms.Select(code => new { unitId = Guid.NewGuid(), code }).ToArray(),
        establishment = new { name = "Hôtel de test", email = "reception@hotel.test" },
    };

    /// <summary>Contenu de <c>stay.checked_out</c> v1.</summary>
    public static object CheckedOut(Guid reservation, string reference, Guid hotel, Guid? guest, DateTimeOffset? at = null) => new
    {
        reservationId = reservation, reference, establishmentId = hotel, clientSubject = guest, checkedOutAt = at ?? DateTimeOffset.UtcNow,
        establishment = new { name = "Hôtel de test", email = "reception@hotel.test" },
    };

    /// <summary>Contenu de <c>stay.departure_passed</c> v1 : l'heure de départ <paramref name="departureAt"/> est passée.</summary>
    public static object DeparturePassed(Guid reservation, string reference, Guid hotel, Guid? guest, DateTimeOffset departureAt) => new
    {
        reservationId = reservation, reference, establishmentId = hotel, clientSubject = guest,
        checkOut = DateOnly.FromDateTime(departureAt.UtcDateTime).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        departureAt,
        establishment = new { name = "Hôtel de test", email = "reception@hotel.test" },
    };

    /// <summary>Contenu de <c>stay.extended</c> v1, avec les montants que ce service ne lit pas.</summary>
    public static object Extended(
        Guid reservation, string reference, Guid hotel, Guid? guest, DateOnly checkOut, DateTimeOffset departureAt, int addedNights = 1) => new
    {
        reservationId = reservation, reference, establishmentId = hotel, clientSubject = guest,
        checkOut = checkOut.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        departureAt, lateCheckout = addedNights == 0, addedNights,
        addedAmount = 25000 * addedNights, totalAmount = 75000, currency = "XOF",
        establishment = new { name = "Hôtel de test", email = "reception@hotel.test" },
    };

    /// <summary>Contenu de <c>reservation.cancelled</c> v1.</summary>
    public static object Cancelled(Guid reservation, string reference, Guid hotel, Guid? guest) => new
    {
        reservationId = reservation, reference, establishmentId = hotel, clientSubject = guest, cancelledBy = "CLIENT",
        reason = "Changement de programme", cancelledAt = DateTimeOffset.UtcNow, paidAmount = 0, refundAmount = 0, currency = "XOF",
        contact = new { name = "Mariam Koné", email = "contact@example.test", phone = "+2250700000000" },
        establishment = new { name = "Hôtel de test", email = "reception@hotel.test" },
    };

    /// <summary>Contenu de <c>reservation.rejected</c> ou <c>reservation.expired</c> v1 (mêmes champs lus).</summary>
    public static object Ended(Guid reservation, string reference, Guid hotel, Guid? guest, DateOnly checkIn, DateOnly checkOut) => new
    {
        reservationId = reservation, reference, establishmentId = hotel, clientSubject = guest,
        checkIn = checkIn.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        checkOut = checkOut.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        reason = "Établissement complet ces dates-là.",
        establishment = new { name = "Hôtel de test", email = "reception@hotel.test" },
    };
}
