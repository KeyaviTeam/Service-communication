using System.Text.Json;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Events;
using Atoo.Communication.Api.Messaging.Application;
using Atoo.Communication.Api.Messaging.Domain;
using Atoo.Communication.Tests.Calls.Domain;

namespace Atoo.Communication.Tests.Events;

/// <summary>
/// Les commandes <c>notification.send</c> : bon destinataire, bon type pour
/// l'hôtel, et rien pour ATOO. C'est ce que le service Notification valide.
/// </summary>
public sealed class PushCommandsTests
{
    private static readonly Guid Conversation = Guid.NewGuid();
    private static readonly Guid Message = Guid.NewGuid();

    private static JsonElement Data(Api.Persistence.OutboxMessage message)
    {
        Assert.Equal("atoo.commands", message.Exchange);
        Assert.Equal("notification.send.v1", message.RoutingKey);
        var root = JsonDocument.Parse(message.Payload).RootElement;
        Assert.Equal("notification.send", root.GetProperty("type").GetString());
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal("communication-service", root.GetProperty("producer").GetString());
        var data = root.GetProperty("data");
        Assert.Equal("PUSH", data.GetProperty("channel").GetString());
        Assert.Equal("free", data.GetProperty("template").GetString());
        return data;
    }

    [Fact]
    public void Message_de_l_hotel_au_voyageur_part_vers_son_telephone()
    {
        var push = PushCommands.ForMessage(new MessagePushEvent(
            Conversation, Message, ConversationKind.Stay, ConversationSide.Guest,
            Given.Guest, Given.Hotel, "Votre chambre est prête.", "Awa Koné", "R-2026-00123"), Given.Now);

        var data = Data(push!);
        Assert.Equal(Given.Guest, data.GetProperty("recipient").GetProperty("subject").GetGuid());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("recipient").GetProperty("establishment").ValueKind);
        Assert.Equal("Message de l'hôtel", data.GetProperty("variables").GetProperty("title").GetString());
        Assert.Equal("Votre chambre est prête.", data.GetProperty("variables").GetProperty("body").GetString());
        Assert.Equal("R-2026-00123", data.GetProperty("variables").GetProperty("reference").GetString());
    }

    [Fact]
    public void Message_du_voyageur_part_vers_la_reception_de_son_hotel()
    {
        var push = PushCommands.ForMessage(new MessagePushEvent(
            Conversation, Message, ConversationKind.Stay, ConversationSide.Hotel,
            Given.Guest, Given.Hotel, "Encore deux serviettes svp", "Awa Koné", "R-2026-00123"), Given.Now);

        var data = Data(push!);
        Assert.Equal(Given.Hotel, data.GetProperty("recipient").GetProperty("establishment").GetGuid());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("recipient").GetProperty("subject").ValueKind);
        Assert.Equal("GUEST_MESSAGE", data.GetProperty("variables").GetProperty("type").GetString());
        Assert.Equal("Message de Awa Koné", data.GetProperty("variables").GetProperty("title").GetString());
    }

    [Fact]
    public void Rien_pour_l_equipe_ATOO_ni_sans_destinataire()
    {
        Assert.Null(PushCommands.ForMessage(new MessagePushEvent(
            Conversation, Message, ConversationKind.GuestSupport, ConversationSide.Atoo, Given.Guest, null, "Bonjour"), Given.Now));
        Assert.Null(PushCommands.ForMessage(new MessagePushEvent(
            Conversation, Message, ConversationKind.Stay, ConversationSide.Hotel, Given.Guest, null, "Bonjour"), Given.Now));
    }

    [Fact]
    public void Appel_manque_va_a_la_reception_avec_le_nom_la_chambre_et_l_heure()
    {
        var call = GuestCall.MissedWithNoOneOnDuty(Given.Stay(), Given.ReceptionLine(), Given.Guest, Given.Now);

        var variables = Data(PushCommands.ForMissedCall(call, Given.Now)).GetProperty("variables");

        Assert.Equal("MISSED_CALL", variables.GetProperty("type").GetString());
        Assert.Equal("Appel manqué", variables.GetProperty("title").GetString());
        Assert.Contains(call.CallerName, variables.GetProperty("body").GetString());
        Assert.EndsWith("a appelé à 10 h.", variables.GetProperty("body").GetString());
        Assert.Equal(call.ReservationReference, variables.GetProperty("reference").GetString());
    }
}
