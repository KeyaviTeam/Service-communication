using Atoo.Communication.Api.Messaging.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Atoo.Communication.Api.Persistence;

// Comme pour les appels : le domaine vérifie les règles, les index uniques
// les GARANTISSENT quand deux requêtes arrivent au même instant.

internal sealed class ConversationConfiguration : IEntityTypeConfiguration<Conversation>
{
    public void Configure(EntityTypeBuilder<Conversation> conversation)
    {
        conversation.ToTable("conversation");
        conversation.HasKey(c => c.Id);
        conversation.Property(c => c.ReservationReference).HasMaxLength(64);
        conversation.Property(c => c.GuestName).HasMaxLength(200);
        conversation.Property(c => c.LastMessagePreview).HasMaxLength(MessageRules.PreviewLength);
        conversation.Property(c => c.Version).IsRowVersion();
        conversation.Ignore(c => c.RequesterSide);
        conversation.Ignore(c => c.TeamSide);
        conversation.Ignore(c => c.IsAwaitingTeam);

        // Une seule conversation par sujet, même si le voyageur ouvre l'écran
        // sur deux téléphones au même instant. Plusieurs index portent sur la
        // même colonne : chacun est nommé dès sa déclaration (sinon EF les
        // fusionne, voir la configuration des lignes d'appel).
        conversation.HasIndex(c => c.ReservationReference, "ux_conversation_one_per_stay")
            .IsUnique()
            .HasFilter("kind = 'Stay'")
            .HasDatabaseName("ux_conversation_one_per_stay");

        conversation.HasIndex(c => c.GuestId, "ux_conversation_one_guest_support")
            .IsUnique()
            .HasFilter("kind = 'GuestSupport'")
            .HasDatabaseName("ux_conversation_one_guest_support");

        conversation.HasIndex(c => c.EstablishmentId, "ux_conversation_one_hotel_support")
            .IsUnique()
            .HasFilter("kind = 'HotelSupport'")
            .HasDatabaseName("ux_conversation_one_hotel_support");

        // Boîte de réception d'un hôtel, liste des conversations d'un
        // voyageur, file du support : du plus récent au plus ancien.
        conversation.HasIndex(c => new { c.EstablishmentId, c.LastMessageAt }, "ix_conversation_hotel_inbox")
            .HasDatabaseName("ix_conversation_hotel_inbox");
        conversation.HasIndex(c => new { c.GuestId, c.LastMessageAt }, "ix_conversation_guest")
            .HasDatabaseName("ix_conversation_guest");
        conversation.HasIndex(c => new { c.Kind, c.LastMessageAt }, "ix_conversation_kind")
            .HasDatabaseName("ix_conversation_kind");
    }
}

internal sealed class MessageConfiguration : IEntityTypeConfiguration<Message>
{
    public void Configure(EntityTypeBuilder<Message> message)
    {
        message.ToTable("message");
        message.HasKey(m => m.Id);
        message.Property(m => m.Text).HasMaxLength(MessageRules.MaxLength);
        message.Property(m => m.ReservationReference).HasMaxLength(64);

        // Numéro attribué par PostgreSQL à l'insertion (identité « ALWAYS » :
        // personne ne peut le choisir à sa place).
        message.Property(m => m.Number).UseIdentityAlwaysColumn();
        message.HasIndex(m => m.Number).IsUnique();

        // Pages de messages et comptage des non lus d'une conversation.
        message.HasIndex(m => new { m.ConversationId, m.Number });

        // Le même message renvoyé (réseau coupé) n'est enregistré qu'une fois.
        message.HasIndex(m => new { m.ConversationId, m.AuthorId, m.ClientMessageId })
            .IsUnique()
            .HasDatabaseName("ux_message_client_message_id");

        // Limite de messages par minute et par auteur.
        message.HasIndex(m => new { m.AuthorId, m.CreatedAt });

        // Un message ne se supprime pas : la conversation non plus.
        message.HasOne<Conversation>()
            .WithMany()
            .HasForeignKey(m => m.ConversationId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
