using Atoo.Communication.Api.Staff;
using Atoo.Communication.Api.Stays;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Atoo.Communication.Api.Persistence;

internal sealed class StaffAccessConfiguration : IEntityTypeConfiguration<StaffAccess>
{
    public void Configure(EntityTypeBuilder<StaffAccess> access)
    {
        access.ToTable("staff_access", t => t.HasCheckConstraint("ck_staff_access_revision", "revision >= 0"));

        // Une seule ligne par (hôtel, personne) : la mise à jour se fait en
        // une instruction atomique (voir StaffAccessService).
        access.HasKey(a => new { a.EstablishmentId, a.Subject });
        access.Property(a => a.Permissions).HasColumnType("text[]");
    }
}

/// <summary>
/// Un message déjà traité (inbox) : son identifiant suffit à reconnaître un
/// renvoi de RabbitMQ.
/// </summary>
public sealed class ProcessedMessage
{
    public Guid MessageId { get; private set; }

    /// <summary>Ce qui a traité le message : ici, son type.</summary>
    public string Handler { get; private set; } = string.Empty;

    public DateTimeOffset ProcessedAt { get; private set; }
}

internal sealed class ProcessedMessageConfiguration : IEntityTypeConfiguration<ProcessedMessage>
{
    public void Configure(EntityTypeBuilder<ProcessedMessage> message)
    {
        // Même table que celle du guide RabbitMQ d'atoo-infra.
        message.ToTable("processed_messages");
        message.HasKey(m => new { m.MessageId, m.Handler });
        message.Property(m => m.Handler).HasMaxLength(100);
        message.Property(m => m.ProcessedAt).HasDefaultValueSql("now()");
    }
}

internal sealed class StayConfiguration : IEntityTypeConfiguration<Stay>
{
    public void Configure(EntityTypeBuilder<Stay> stay)
    {
        stay.ToTable("stays", t => t.HasCheckConstraint("ck_stays_dates", "check_out >= check_in"));
        stay.HasKey(s => s.ReservationId);
        stay.Property(s => s.Reference).HasMaxLength(64);
        stay.Property(s => s.GuestName).HasMaxLength(Stay.GuestNameMaxLength);
        stay.Property(s => s.Rooms).HasMaxLength(Stay.RoomsMaxLength);
        stay.Property(s => s.Version).IsRowVersion();
        stay.Ignore(s => s.IsConfirmed);
        stay.Ignore(s => s.IsCancelled);
        stay.Ignore(s => s.IsActive);
        stay.Ignore(s => s.GuestContactEndsAt);

        // L'appli désigne un séjour par sa référence : une seule ligne par
        // référence, et la recherche d'un voyageur (référence + compte) est directe.
        stay.HasIndex(s => s.Reference).IsUnique();
    }
}
