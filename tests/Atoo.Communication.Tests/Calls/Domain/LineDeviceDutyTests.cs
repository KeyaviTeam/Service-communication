using Atoo.Communication.Api.Calls.Domain;
using static Atoo.Communication.Tests.Calls.Domain.Given;

namespace Atoo.Communication.Tests.Calls.Domain;

public sealed class ContactWindowTests
{
    // Fuseau fictif UTC+3 : il fait apparaître l'écart entre « aujourd'hui »
    // sur le serveur (UTC) et « aujourd'hui » à l'hôtel.
    private static readonly TimeZoneInfo UtcPlus3 =
        TimeZoneInfo.CreateCustomTimeZone("Test+3", TimeSpan.FromHours(3), "Test+3", "Test+3");

    private static StayContext Stay(bool isActive = true) =>
        Given.Stay(isActive) with { HotelTimeZone = UtcPlus3 };

    // Arrivée le 5 décembre, départ le 7 (voir Given.Stay).
    private static DateTimeOffset HotelTime(int day, int hour, int minute = 0) =>
        new(2026, 12, day, hour, minute, 0, TimeSpan.FromHours(3));

    [Fact]
    public void Ouverte_trois_jours_avant_l_arrivee()
    {
        Assert.False(ContactWindow.IsOpen(Stay(), HotelTime(day: 1, hour: 23, minute: 59)));
        Assert.True(ContactWindow.IsOpen(Stay(), HotelTime(day: 2, hour: 0)));
    }

    [Fact]
    public void Ouverte_jusqu_a_la_fin_du_jour_de_depart()
    {
        Assert.True(ContactWindow.IsOpen(Stay(), HotelTime(day: 7, hour: 23, minute: 59)));
        Assert.False(ContactWindow.IsOpen(Stay(), HotelTime(day: 8, hour: 0)));
    }

    [Fact]
    public void Le_jour_se_juge_a_l_heure_de_l_hotel()
    {
        // 1er décembre, 22 h UTC = 2 décembre, 1 h à l'hôtel : déjà ouvert.
        var serverTime = new DateTimeOffset(2026, 12, 1, 22, 0, 0, TimeSpan.Zero);

        Assert.True(ContactWindow.IsOpen(Stay(), serverTime));
    }

    [Fact]
    public void Fermee_pour_une_reservation_annulee()
    {
        Assert.False(ContactWindow.IsOpen(Stay(isActive: false), HotelTime(day: 5, hour: 12)));
    }

    [Fact]
    public void Fermee_des_l_heure_de_depart_passee_meme_le_jour_du_depart()
    {
        // Départ à 12 h, heure de l'hôtel, le 7 : le jour de départ ne suffit plus.
        var stay = Stay() with { GuestContactEndsAt = HotelTime(day: 7, hour: 12) };

        Assert.True(ContactWindow.IsOpen(stay, HotelTime(day: 7, hour: 11, minute: 59)));
        Assert.False(ContactWindow.IsOpen(stay, HotelTime(day: 7, hour: 12)));
    }
}

public sealed class CallLineTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Une_ligne_a_un_nom(string name)
    {
        Assert.Equal(RuleCode.InvalidLineSettings,
            Refusal(() => CallLine.Create(Hotel, name, true, CallLine.DefaultRingTimeout, Now)));
    }

    [Fact]
    public void Le_nom_est_nettoye_et_limite()
    {
        Assert.Equal("Réception", CallLine.Create(Hotel, "  Réception  ", true, CallLine.DefaultRingTimeout, Now).Name);
        Assert.Equal(RuleCode.InvalidLineSettings,
            Refusal(() => CallLine.Create(Hotel, new string('x', CallLine.MaxNameLength + 1), true, CallLine.DefaultRingTimeout, Now)));
    }

    [Theory]
    [InlineData(9, false)]
    [InlineData(10, true)]
    [InlineData(60, true)]
    [InlineData(61, false)]
    public void Le_delai_de_sonnerie_va_de_10_a_60_secondes(int seconds, bool accepted)
    {
        var line = ReceptionLine();

        if (accepted)
        {
            line.SetRingTimeout(TimeSpan.FromSeconds(seconds), Now);
            Assert.Equal(seconds, line.RingTimeoutSeconds);
        }
        else
        {
            Assert.Equal(RuleCode.InvalidLineSettings, Refusal(() => line.SetRingTimeout(TimeSpan.FromSeconds(seconds), Now)));
        }
    }

    [Fact]
    public void Une_ligne_n_est_pas_sa_propre_ligne_de_secours()
    {
        var line = ReceptionLine();

        Assert.Equal(RuleCode.InvalidLineSettings, Refusal(() => line.SetBackup(line, Now)));
    }

    [Fact]
    public void La_ligne_de_secours_appartient_au_meme_hotel()
    {
        var otherHotelLine = CallLine.Create(OtherHotel, "Direction", false, CallLine.DefaultRingTimeout, Now);

        Assert.Equal(RuleCode.InvalidLineSettings, Refusal(() => ReceptionLine().SetBackup(otherHotelLine, Now)));
    }

    [Fact]
    public void Remplacer_les_membres_garde_les_anciens_et_ignore_les_doublons()
    {
        var line = ReceptionLine();
        line.ReplaceMembers([Awa], Now);

        line.ReplaceMembers([Awa, Brice, Brice], Now.AddDays(1));

        Assert.Equal(2, line.Members.Count);
        Assert.Equal(Now, line.Members.Single(m => m.EmployeeId == Awa).AddedAt);
        Assert.True(line.HasMember(Brice));
    }

    [Fact]
    public void Retirer_un_membre()
    {
        var line = ReceptionLine();
        line.ReplaceMembers([Awa, Brice], Now);

        line.ReplaceMembers([Brice], Now);

        Assert.False(line.HasMember(Awa));
    }

    [Fact]
    public void Une_ligne_compte_au_plus_50_membres()
    {
        var tooMany = Enumerable.Range(0, CallLine.MaxMembers + 1).Select(_ => Guid.NewGuid());

        Assert.Equal(RuleCode.InvalidLineSettings, Refusal(() => ReceptionLine().ReplaceMembers(tooMany, Now)));
    }
}

public sealed class CallDeviceTests
{
    [Fact]
    public void Un_poste_reconnait_son_secret_et_seulement_lui()
    {
        var (device, secret) = CallDevice.Register(Hotel, "Tablette accueil", Awa, Now);

        Assert.True(device.Accepts(secret));
        Assert.False(device.Accepts(secret + "x"));
        Assert.False(device.Accepts(""));
        Assert.False(device.Accepts(null));
    }

    [Fact]
    public void Le_secret_n_est_jamais_stocke_en_clair()
    {
        var (device, secret) = CallDevice.Register(Hotel, "Tablette accueil", Awa, Now);

        Assert.NotEqual(System.Text.Encoding.UTF8.GetBytes(secret), device.SecretHash);
        Assert.Equal(32, device.SecretHash.Length);
    }

    [Fact]
    public void Chaque_poste_a_son_propre_secret()
    {
        var (_, first) = CallDevice.Register(Hotel, "Poste 1", Awa, Now);
        var (_, second) = CallDevice.Register(Hotel, "Poste 2", Awa, Now);

        Assert.NotEqual(first, second);
        // 32 octets aléatoires encodés en base64url : 43 caractères.
        Assert.Equal(43, first.Length);
    }

    [Fact]
    public void Un_poste_revoque_n_est_plus_accepte()
    {
        var (device, secret) = CallDevice.Register(Hotel, "Tablette accueil", Awa, Now);

        device.Revoke(Awa, Now.AddDays(1));

        Assert.False(device.Accepts(secret));
    }

    [Fact]
    public void Un_poste_a_un_nom()
    {
        Assert.Equal(RuleCode.InvalidRequest, Refusal(() => CallDevice.Register(Hotel, " ", Awa, Now)));
    }
}

public sealed class DutySessionTests
{
    private static CallDevice Device() => CallDevice.Register(Hotel, "Tablette accueil", Awa, Now).Device;

    [Fact]
    public void Un_employe_de_service_sonne()
    {
        var duty = DutySession.Start(Awa, Device(), Now);

        Assert.True(duty.IsRingable(Now));
        Assert.Equal(Hotel, duty.EstablishmentId);
    }

    [Fact]
    public void Pas_de_service_sur_un_poste_revoque()
    {
        var device = Device();
        device.Revoke(Awa, Now);

        Assert.Equal(RuleCode.DeviceNotAuthorized, Refusal(() => DutySession.Start(Awa, device, Now)));
    }

    [Fact]
    public void Un_poste_muet_depuis_90_secondes_ne_sonne_plus()
    {
        var duty = DutySession.Start(Awa, Device(), Now);

        Assert.True(duty.IsRingable(Now + DutySession.HeartbeatTolerance));
        Assert.False(duty.IsRingable(Now + DutySession.HeartbeatTolerance + TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void Un_signe_de_vie_le_fait_sonner_a_nouveau()
    {
        var duty = DutySession.Start(Awa, Device(), Now);
        var later = Now + TimeSpan.FromMinutes(5);

        duty.Heartbeat(later);

        Assert.True(duty.IsRingable(later));
    }

    [Fact]
    public void Le_service_s_arrete_seul_apres_12_heures()
    {
        var duty = DutySession.Start(Awa, Device(), Now);
        var end = Now + DutySession.MaxLength;

        Assert.False(duty.IsActive(end));
        Assert.Equal(RuleCode.DutyNotActive, Refusal(() => duty.Heartbeat(end)));
    }

    [Fact]
    public void Quitter_son_service()
    {
        var duty = DutySession.Start(Awa, Device(), Now);

        duty.End(DutyEndReason.Manual, Now.AddHours(1));
        duty.End(DutyEndReason.Replaced, Now.AddHours(2));

        Assert.False(duty.IsRingable(Now.AddHours(1)));
        Assert.Equal(DutyEndReason.Manual, duty.EndReason);
        Assert.Equal(RuleCode.DutyNotActive, Refusal(() => duty.Heartbeat(Now.AddHours(1))));
    }
}
