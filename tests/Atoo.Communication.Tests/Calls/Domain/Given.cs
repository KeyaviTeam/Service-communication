using Atoo.Communication.Api.Calls.Domain;

namespace Atoo.Communication.Tests.Calls.Domain;

/// <summary>Données de départ des tests du domaine, lisibles d'un coup d'œil.</summary>
internal static class Given
{
    public static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    public static readonly Guid Hotel = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid OtherHotel = Guid.Parse("22222222-2222-2222-2222-222222222222");

    public static readonly Guid Guest = Guid.Parse("33333333-3333-3333-3333-333333333333");

    // Employés de la ligne Réception…
    public static readonly Guid Awa = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid Brice = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");

    // …et de la ligne de secours.
    public static readonly Guid Chef = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");

    // Employé qui n'a pas sonné.
    public static readonly Guid Outsider = Guid.Parse("cccccccc-0000-0000-0000-000000000001");

    public static StayContext Stay(bool isActive = true) => new(
        Reference: "ATOO-2026-0042",
        EstablishmentId: Hotel,
        GuestName: "Mariam Koné",
        RoomNumber: "204",
        CheckIn: new DateOnly(2026, 12, 5),
        CheckOut: new DateOnly(2026, 12, 7),
        IsActive: isActive,
        HotelTimeZone: TimeZoneInfo.Utc);

    public static CallLine ReceptionLine() =>
        CallLine.Create(Hotel, "Réception", isGuestEntry: true, CallLine.DefaultRingTimeout, Now);

    /// <summary>Appel qui sonne chez Awa et Brice, à l'instant <see cref="Now"/>.</summary>
    public static GuestCall RingingCall() =>
        GuestCall.Start(Stay(), ReceptionLine(), Guest, [Awa, Brice], Now);

    public static RuleCode Refusal(Action action) => Assert.Throws<RuleException>(action).Code;
}
