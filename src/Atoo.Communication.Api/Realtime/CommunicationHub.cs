using System.Security.Claims;
using Atoo.Communication.Api.Security;
using Microsoft.AspNetCore.Authorization;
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
/// À la connexion, chacun rejoint uniquement SES groupes, d'après son jeton.
/// Un message n'est jamais diffusé à tous.
/// </para>
/// </remarks>
[Authorize]
public sealed class CommunicationHub : Hub
{
    public override async Task OnConnectedAsync()
    {
        var groups = HubGroups.For(Context.User!);

        // Agent ATOO sans permission de support, employé sans hôtel : rien à recevoir ici.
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

    /// <summary>Un employé : les appels qui sonnent chez lui.</summary>
    public static string Employee(Guid employeeId) => $"employee:{employeeId}";

    /// <summary>Les employés d'un hôtel qui répondent aux messages.</summary>
    public static string HotelMessages(Guid hotelId) => $"hotel-messages:{hotelId}";

    /// <summary>Les groupes que ce jeton autorise, et seulement ceux-là.</summary>
    public static IReadOnlyList<string> For(ClaimsPrincipal user)
    {
        if (CallerIdentity.SubjectId(user) is not { } subject)
        {
            return [];
        }
        if (user.HasClaim(AtooClaims.PrincipalType, PrincipalTypes.Client))
        {
            return [Guest(subject)];
        }
        if (CallerIdentity.IsHotelEmployee(user))
        {
            return CallerIdentity.HasPermission(user, AtooPermissions.MessagesReply)
                ? [Employee(subject), HotelMessages(CallerIdentity.RequireHotelId(user))]
                : [Employee(subject)];
        }
        if (CallerIdentity.IsSupportAgent(user))
        {
            return [AtooSupport];
        }
        return [];
    }
}
