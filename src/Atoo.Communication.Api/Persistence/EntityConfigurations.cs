using Atoo.Communication.Api.Calls.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Atoo.Communication.Api.Persistence;

// Les noms de tables et de colonnes sont en snake_case (convention activée
// dans DatabaseSetup), comme dans les bases des services Spring.
//
// Plusieurs règles du domaine sont doublées d'un index unique : le domaine
// vérifie la règle, la base la GARANTIT, même quand deux requêtes arrivent
// au même instant sur deux instances du service.

internal sealed class CallLineConfiguration : IEntityTypeConfiguration<CallLine>
{
    public void Configure(EntityTypeBuilder<CallLine> line)
    {
        line.ToTable("call_line");
        line.HasKey(l => l.Id);
        line.Property(l => l.Name).HasMaxLength(CallLine.MaxNameLength);
        line.Ignore(l => l.RingTimeout);

        // Deux index sur la même colonne : chacun DOIT être nommé dès sa
        // déclaration, sinon EF les fusionne en un seul (constaté à la relecture
        // du SQL de la première migration).

        // Une seule ligne d'entrée des voyageurs par hôtel.
        line.HasIndex(l => l.EstablishmentId, "ux_call_line_one_guest_entry_per_hotel")
            .IsUnique()
            .HasFilter("is_guest_entry")
            .HasDatabaseName("ux_call_line_one_guest_entry_per_hotel");

        // Les lignes d'un hôtel.
        line.HasIndex(l => l.EstablishmentId, "ix_call_line_establishment")
            .HasDatabaseName("ix_call_line_establishment");

        // Supprimer la ligne de secours retire simplement la bascule.
        line.HasOne<CallLine>()
            .WithMany()
            .HasForeignKey(l => l.BackupLineId)
            .OnDelete(DeleteBehavior.SetNull);

        line.HasMany(l => l.Members)
            .WithOne()
            .HasForeignKey(m => m.LineId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class LineMemberConfiguration : IEntityTypeConfiguration<LineMember>
{
    public void Configure(EntityTypeBuilder<LineMember> member)
    {
        member.ToTable("line_member");
        member.HasKey(m => new { m.LineId, m.EmployeeId });

        // « Sur quelles lignes est cet employé ? », à chaque prise de service.
        member.HasIndex(m => m.EmployeeId);
    }
}

internal sealed class CallDeviceConfiguration : IEntityTypeConfiguration<CallDevice>
{
    public void Configure(EntityTypeBuilder<CallDevice> device)
    {
        device.ToTable("call_device");
        device.HasKey(d => d.Id);
        device.Property(d => d.Label).HasMaxLength(CallDevice.MaxLabelLength);
        device.Property(d => d.SecretHash).HasMaxLength(32);
        device.Ignore(d => d.IsRevoked);
        device.HasIndex(d => d.EstablishmentId);
    }
}

internal sealed class DutySessionConfiguration : IEntityTypeConfiguration<DutySession>
{
    public void Configure(EntityTypeBuilder<DutySession> duty)
    {
        duty.ToTable("duty_session");
        duty.HasKey(d => d.Id);

        // Un seul service ouvert par employé et par hôtel : on ne peut pas
        // sonner sur deux postes à la fois parce que deux prises de service
        // sont arrivées au même instant.
        duty.HasIndex(d => new { d.EmployeeId, d.EstablishmentId })
            .IsUnique()
            .HasFilter("ended_at IS NULL")
            .HasDatabaseName("ux_duty_session_one_open_per_employee");

        // « Qui est de service dans cet hôtel ? », à chaque appel.
        duty.HasIndex(d => d.EstablishmentId)
            .HasFilter("ended_at IS NULL")
            .HasDatabaseName("ix_duty_session_open_by_hotel");

        // Un poste ne se supprime pas tant qu'un service y fait référence :
        // on le révoque, l'historique reste lisible.
        duty.HasOne<CallDevice>()
            .WithMany()
            .HasForeignKey(d => d.DeviceId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class GuestCallConfiguration : IEntityTypeConfiguration<GuestCall>
{
    /// <summary>
    /// Valeurs écrites en base pour les appels encore vivants. Elles doivent
    /// rester identiques aux noms de <see cref="CallStatus"/> : un test le vérifie.
    /// </summary>
    internal const string OngoingFilter = "status IN ('Ringing', 'Answered')";

    public void Configure(EntityTypeBuilder<GuestCall> call)
    {
        call.ToTable("guest_call");
        call.HasKey(c => c.Id);
        call.Property(c => c.ReservationReference).HasMaxLength(64);
        call.Property(c => c.CallerName).HasMaxLength(200);
        call.Property(c => c.RoomNumber).HasMaxLength(20);
        call.Property(c => c.AgentJobId).HasMaxLength(100);
        call.Property(c => c.HotelName).HasMaxLength(GuestCall.HotelNameMaxLength);
        call.Property(c => c.AgentSummaryJson).HasMaxLength(GuestCall.AgentSummaryMaxLength);
        call.Ignore(c => c.IsOngoing);
        call.Ignore(c => c.EveryoneDeclined);

        // Colonne système « xmin » de PostgreSQL : elle change à chaque
        // modification de la ligne. Deux décrochés simultanés partent de la
        // même version ; le second enregistrement est refusé.
        call.Property(c => c.Version).IsRowVersion();

        // Un seul appel vivant par réservation, même si le voyageur appuie
        // deux fois très vite, ou depuis deux téléphones.
        call.HasIndex(c => c.ReservationReference)
            .IsUnique()
            .HasFilter(OngoingFilter)
            .HasDatabaseName("ux_guest_call_one_ongoing_per_reservation");

        // Le minuteur cherche chaque seconde les appels dont la sonnerie a expiré.
        call.HasIndex(c => c.RingDeadline)
            .HasFilter("status = 'Ringing'")
            .HasDatabaseName("ix_guest_call_ringing_deadline");

        // Limite de 5 tentatives en 10 minutes par voyageur.
        call.HasIndex(c => new { c.CallerId, c.CreatedAt });

        // Historique et appels manqués d'un hôtel, du plus récent au plus ancien.
        call.HasIndex(c => new { c.EstablishmentId, c.CreatedAt });

        call.HasOne<CallLine>()
            .WithMany()
            .HasForeignKey(c => c.LineId)
            .OnDelete(DeleteBehavior.Restrict);

        call.HasMany(c => c.Rings)
            .WithOne()
            .HasForeignKey(r => r.CallId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class VirtualReceptionistConfiguration : IEntityTypeConfiguration<VirtualReceptionist>
{
    public void Configure(EntityTypeBuilder<VirtualReceptionist> receptionist)
    {
        // Une ligne par hôtel, créée au premier enregistrement depuis Business.
        receptionist.ToTable("virtual_receptionist");
        receptionist.HasKey(r => r.EstablishmentId);
        receptionist.Property(r => r.Notes).HasMaxLength(VirtualReceptionist.NotesMaxLength);
        receptionist.Property(r => r.Version).IsRowVersion();
    }
}

internal sealed class CallRingConfiguration : IEntityTypeConfiguration<CallRing>
{
    public void Configure(EntityTypeBuilder<CallRing> ring)
    {
        ring.ToTable("call_ring");
        ring.HasKey(r => new { r.CallId, r.EmployeeId });
    }
}
