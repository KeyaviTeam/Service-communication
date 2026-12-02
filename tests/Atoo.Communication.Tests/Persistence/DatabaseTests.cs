using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Persistence;
using Atoo.Communication.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Atoo.Communication.Tests.Persistence;

/// <summary>
/// Ce que la base GARANTIT, même quand le code applicatif se ferait
/// surprendre par deux requêtes simultanées.
/// </summary>
/// <remarks>
/// Tous les tests partagent la même base : chacun crée son propre hôtel et
/// ses propres réservations (identifiants neufs), pour ne jamais dépendre
/// d'un autre test.
/// </remarks>
[Collection(PostgresTestGroup.Name)]
public sealed class DatabaseTests(PostgresFixture db)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Awa = Guid.NewGuid();
    private static readonly Guid Brice = Guid.NewGuid();

    private static StayContext NewStay(Guid hotel) => new(
        Reference: $"ATOO-{Guid.NewGuid():N}"[..20],
        EstablishmentId: hotel,
        GuestName: "Mariam Koné",
        RoomNumber: "204",
        CheckIn: new DateOnly(2026, 12, 5),
        CheckOut: new DateOnly(2026, 12, 7),
        IsActive: true,
        HotelTimeZone: TimeZoneInfo.Utc);

    /// <summary>Crée et enregistre un hôtel avec sa ligne Réception.</summary>
    private async Task<CallLine> SavedReceptionLine(Guid? hotel = null)
    {
        var line = CallLine.Create(hotel ?? Guid.NewGuid(), "Réception", isGuestEntry: true, CallLine.DefaultRingTimeout, Now);
        line.ReplaceMembers([Awa, Brice], Now);
        await using var context = db.NewContext();
        context.CallLines.Add(line);
        await context.SaveChangesAsync();
        return line;
    }

    private async Task<GuestCall> SavedRingingCall(CallLine line, StayContext? stay = null)
    {
        var call = GuestCall.Start(stay ?? NewStay(line.EstablishmentId), line, Guid.NewGuid(), [Awa, Brice], Now);
        await using var context = db.NewContext();
        context.GuestCalls.Add(call);
        await context.SaveChangesAsync();
        return call;
    }

    private static string? ViolatedConstraint(DbUpdateException error) =>
        (error.InnerException as PostgresException)?.ConstraintName;

    // ------------------------------------------------------------ Schéma

    [Fact]
    public async Task Les_migrations_couvrent_tout_le_modele()
    {
        // Échoue si quelqu'un modifie une entité sans générer de migration :
        // la production n'aurait pas la colonne attendue.
        await using var context = db.NewContext();

        Assert.False(context.Database.HasPendingModelChanges());
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public void Le_filtre_des_appels_vivants_correspond_aux_noms_des_etats()
    {
        // L'index « un seul appel vivant » est écrit en SQL brut : si un état
        // était renommé dans le code, l'index ne protégerait plus rien.
        Assert.Contains($"'{CallStatus.Ringing}'", GuestCallConfiguration.OngoingFilter, StringComparison.Ordinal);
        Assert.Contains($"'{CallStatus.Answered}'", GuestCallConfiguration.OngoingFilter, StringComparison.Ordinal);
    }

    // ------------------------------------------------- Aller-retour fidèle

    [Fact]
    public async Task Un_appel_est_relu_tel_qu_il_a_ete_enregistre()
    {
        var line = await SavedReceptionLine();
        var saved = await SavedRingingCall(line);

        await using var context = db.NewContext();
        var loaded = await context.GuestCalls.Include(c => c.Rings).SingleAsync(c => c.Id == saved.Id);

        Assert.Equal(CallStatus.Ringing, loaded.Status);
        Assert.Equal(saved.RingDeadline, loaded.RingDeadline);
        Assert.Equal(saved.ReservationReference, loaded.ReservationReference);
        Assert.Equal(new[] { Awa, Brice }.Order(), loaded.Rings.Select(r => r.EmployeeId).Order());
    }

    [Fact]
    public async Task Les_etats_sont_ecrits_en_toutes_lettres()
    {
        var call = await SavedRingingCall(await SavedReceptionLine());

        await using var context = db.NewContext();
        var status = await context.Database
            .SqlQuery<string>($"SELECT status AS \"Value\" FROM guest_call WHERE id = {call.Id}")
            .SingleAsync();

        Assert.Equal("Ringing", status);
    }

    [Fact]
    public async Task Retirer_un_membre_le_retire_aussi_en_base()
    {
        var line = await SavedReceptionLine();

        await using (var context = db.NewContext())
        {
            var loaded = await context.CallLines.Include(l => l.Members).SingleAsync(l => l.Id == line.Id);
            loaded.ReplaceMembers([Brice], Now);
            await context.SaveChangesAsync();
        }

        await using var check = db.NewContext();
        var members = await check.CallLines.Where(l => l.Id == line.Id).SelectMany(l => l.Members).ToListAsync();
        Assert.Equal(Brice, Assert.Single(members).EmployeeId);
    }

    [Fact]
    public async Task Un_poste_reconnait_encore_son_secret_apres_relecture()
    {
        var (device, secret) = CallDevice.Register(Guid.NewGuid(), "Tablette accueil", Awa, Now);
        await using (var context = db.NewContext())
        {
            context.CallDevices.Add(device);
            await context.SaveChangesAsync();
        }

        await using var check = db.NewContext();
        var loaded = await check.CallDevices.SingleAsync(d => d.Id == device.Id);

        Assert.True(loaded.Accepts(secret));
        Assert.False(loaded.Accepts("un-autre-secret"));
    }

    // ------------------------------------------ Deux décrochés simultanés

    [Fact]
    public async Task Deux_decroches_au_meme_instant_un_seul_gagne()
    {
        var call = await SavedRingingCall(await SavedReceptionLine());

        // Deux requêtes lisent l'appel au même moment : chacune le voit sonner.
        await using var awaRequest = db.NewContext();
        await using var briceRequest = db.NewContext();
        var seenByAwa = await awaRequest.GuestCalls.Include(c => c.Rings).SingleAsync(c => c.Id == call.Id);
        var seenByBrice = await briceRequest.GuestCalls.Include(c => c.Rings).SingleAsync(c => c.Id == call.Id);

        seenByAwa.Answer(Awa, Now.AddSeconds(3));
        seenByBrice.Answer(Brice, Now.AddSeconds(3));

        await awaRequest.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => briceRequest.SaveChangesAsync());

        await using var check = db.NewContext();
        Assert.Equal(Awa, (await check.GuestCalls.SingleAsync(c => c.Id == call.Id)).AnsweredBy);
    }

    // ----------------------------------- Un seul appel vivant par séjour

    [Fact]
    public async Task Deux_appels_vivants_pour_la_meme_reservation_sont_refuses()
    {
        var line = await SavedReceptionLine();
        var stay = NewStay(line.EstablishmentId);
        await SavedRingingCall(line, stay);

        // Le voyageur a appuyé deux fois très vite : les deux requêtes ont
        // passé la vérification applicative avant que l'une n'enregistre.
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => SavedRingingCall(line, stay));

        Assert.Equal("ux_guest_call_one_ongoing_per_reservation", ViolatedConstraint(error));
    }

    [Fact]
    public async Task Une_fois_l_appel_termine_on_peut_rappeler()
    {
        var line = await SavedReceptionLine();
        var stay = NewStay(line.EstablishmentId);
        var first = await SavedRingingCall(line, stay);

        await using (var context = db.NewContext())
        {
            var loaded = await context.GuestCalls.SingleAsync(c => c.Id == first.Id);
            loaded.HangUpByCaller(loaded.CallerId, Now.AddSeconds(5));
            await context.SaveChangesAsync();
        }

        var second = await SavedRingingCall(line, stay);
        Assert.NotEqual(first.Id, second.Id);
    }

    // ------------------------------------ Une seule ligne d'entrée par hôtel

    [Fact]
    public async Task Un_hotel_n_a_qu_une_ligne_d_entree()
    {
        var line = await SavedReceptionLine();

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => SavedReceptionLine(line.EstablishmentId));

        Assert.Equal("ux_call_line_one_guest_entry_per_hotel", ViolatedConstraint(error));
    }

    [Fact]
    public async Task Un_hotel_peut_avoir_d_autres_lignes()
    {
        var reception = await SavedReceptionLine();
        var roomService = CallLine.Create(reception.EstablishmentId, "Room service", isGuestEntry: false, CallLine.DefaultRingTimeout, Now);

        await using var context = db.NewContext();
        context.CallLines.Add(roomService);
        await context.SaveChangesAsync();
    }

    // ------------------------------------------ Un seul service à la fois

    [Fact]
    public async Task Un_employe_n_a_qu_un_service_ouvert_par_hotel()
    {
        var hotel = Guid.NewGuid();
        var employee = Guid.NewGuid();
        var first = CallDevice.Register(hotel, "Tablette accueil", Awa, Now).Device;
        var second = CallDevice.Register(hotel, "Téléphone de service", Awa, Now).Device;
        await using (var context = db.NewContext())
        {
            context.CallDevices.AddRange(first, second);
            context.DutySessions.Add(DutySession.Start(employee, first, Now));
            await context.SaveChangesAsync();
        }

        await using var other = db.NewContext();
        other.DutySessions.Add(DutySession.Start(employee, second, Now));
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => other.SaveChangesAsync());

        Assert.Equal("ux_duty_session_one_open_per_employee", ViolatedConstraint(error));
    }

    [Fact]
    public async Task Apres_avoir_quitte_son_service_on_peut_le_reprendre()
    {
        var hotel = Guid.NewGuid();
        var employee = Guid.NewGuid();
        var device = CallDevice.Register(hotel, "Tablette accueil", Awa, Now).Device;
        var duty = DutySession.Start(employee, device, Now);
        await using (var context = db.NewContext())
        {
            context.CallDevices.Add(device);
            context.DutySessions.Add(duty);
            await context.SaveChangesAsync();
            duty.End(DutyEndReason.Manual, Now.AddHours(8));
            await context.SaveChangesAsync();
        }

        await using var next = db.NewContext();
        next.DutySessions.Add(DutySession.Start(employee, await next.CallDevices.SingleAsync(d => d.Id == device.Id), Now.AddDays(1)));
        await next.SaveChangesAsync();
    }
}
