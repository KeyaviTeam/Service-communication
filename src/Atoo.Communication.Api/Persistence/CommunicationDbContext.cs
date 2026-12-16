using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Messaging.Domain;
using Atoo.Communication.Api.Staff;
using Atoo.Communication.Api.Stays;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Communication.Api.Persistence;

/// <summary>
/// Base de données du service Communication. Elle n'appartient qu'à ce
/// service : aucun autre service ne la lit ni ne l'écrit, et elle n'a aucune
/// clé étrangère vers une autre base. Les hôtels, employés et réservations
/// sont désignés par leurs identifiants publics. Les droits du personnel y
/// sont une COPIE, tenue à jour par message.
/// </summary>
public sealed class CommunicationDbContext(DbContextOptions<CommunicationDbContext> options) : DbContext(options)
{
    public DbSet<CallLine> CallLines => Set<CallLine>();
    public DbSet<CallDevice> CallDevices => Set<CallDevice>();
    public DbSet<DutySession> DutySessions => Set<DutySession>();
    public DbSet<GuestCall> GuestCalls => Set<GuestCall>();
    public DbSet<VirtualReceptionist> VirtualReceptionists => Set<VirtualReceptionist>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<StaffAccess> StaffAccess => Set<StaffAccess>();
    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();
    public DbSet<Stay> Stays => Set<Stay>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Une classe de configuration par table, dans ce dossier.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CommunicationDbContext).Assembly);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Les états sont écrits en toutes lettres (« Ringing », « Missed »)
        // et non en nombres : la base reste lisible par un humain ou un autre
        // langage, et réordonner une énumération ne corrompt pas les données.
        configurationBuilder.Properties<CallStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<RingStage>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<CallDirection>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<CallEndReason>().HaveConversion<string>().HaveMaxLength(30);
        configurationBuilder.Properties<ReceptionistMode>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<DutyEndReason>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<ConversationKind>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<ConversationSide>().HaveConversion<string>().HaveMaxLength(10);
    }
}
