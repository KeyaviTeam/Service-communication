using System.Security.Claims;
using Atoo.Communication.Api.Security;
using Atoo.Communication.Api.Staff;
using Microsoft.AspNetCore.SignalR;

namespace Atoo.Communication.Api.Realtime;

/// <summary>
/// Canal temps réel du service (appels et messages) : le serveur prévient
/// les applications, une seule connexion par application.
/// </summary>
/// <remarks>
/// <para>
/// Le canal va dans UN SEUL sens. Le hub n'expose aucune méthode appelable
/// par les applications : toute action passe par l'API HTTP, avec ses
/// contrôles. Il n'y a donc rien à attaquer ici.
/// </para>
/// <para>
/// La connexion passe d'abord par la politique <see cref="AtooPolicies.Realtime"/>
/// (posée sur la route du hub) : jeton Keycloak, puis pour un employé, ses
/// droits sur l'hôtel désigné (<c>?establishmentId=</c>). À la connexion,
/// chacun rejoint uniquement SES groupes. Rien n'est jamais diffusé à tous.
/// </para>
/// </remarks>
public sealed class CommunicationHub : Hub
{
    public override async Task OnConnectedAsync()
    {
        var http = Context.GetHttpContext();
        var groups = HubGroups.For(Context.User!, http is null ? null : CallerIdentity.VerifiedStaff(http));

        // Ne devrait pas arriver après la politique ; si c'était le cas, rien à recevoir.
        if (groups.Count == 0)
        {
            Context.Abort();
            return;
        }

        foreach (var group in groups)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, group);
        }
        await base.OnConnectedAsync();
    }
}

/// <summary>Noms des groupes SignalR, et qui y entre.</summary>
public static class HubGroups
{
    /// <summary>Les agents ATOO du support.</summary>
    public const string AtooSupport = "atoo-support";

    /// <summary>Un voyageur : ses appels et ses conversations.</summary>
    public static string Guest(Guid guestId) => $"guest:{guestId}";

    /// <summary>
    /// Un employé, pour UN hôtel : les appels qui sonnent chez lui dans cet
    /// hôtel. Connecté pour un autre hôtel où il travaille aussi, il ne les
    /// reçoit pas (il ne pourrait pas y décrocher sans changer d'hôtel).
    /// </summary>
    public static string Employee(Guid hotelId, Guid employeeId) => $"employee:{hotelId}:{employeeId}";

    /// <summary>Les employés d'un hôtel qui répondent aux messages.</summary>
    public static string HotelMessages(Guid hotelId) => $"hotel-messages:{hotelId}";

    /// <summary>Les groupes que cet appelant peut rejoindre, et seulement ceux-là.</summary>
    /// <param name="verifiedStaff">
    /// Les droits que la politique a vérifiés pour l'employé sur l'hôtel
    /// désigné ; <c>null</c> pour un voyageur ou un agent.
    /// </param>
    public static IReadOnlyList<string> For(ClaimsPrincipal user, StaffAccess? verifiedStaff)
    {
        if (CallerIdentity.SubjectId(user) is not { } subject)
        {
            return [];
        }
        switch (CallerIdentity.Kind(user))
        {
            case CallerKinds.Guest:
                return [Guest(subject)];
            case CallerKinds.Agent:
                return [AtooSupport];
            case CallerKinds.Staff when verifiedStaff is { } access:
                var groups = new List<string>();
                if (access.Allows(AtooPermissions.CallsAnswer))
                {
                    groups.Add(Employee(access.EstablishmentId, subject));
                }
                if (access.Allows(AtooPermissions.MessagesReply))
                {
                    groups.Add(HotelMessages(access.EstablishmentId));
                }
                return groups;
            default:
                return [];
        }
    }
}
