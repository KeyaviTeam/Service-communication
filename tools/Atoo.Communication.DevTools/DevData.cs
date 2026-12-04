namespace Atoo.Communication.DevTools;

/// <summary>
/// Un compte de test du Keycloak d'atoo-infra, et les droits qu'on lui donne
/// dans l'hôtel de démonstration.
/// </summary>
/// <param name="Role">Nom à taper dans <c>jeton &lt;rôle&gt;</c>.</param>
/// <param name="Username"><c>null</c> pour un compte de service.</param>
/// <param name="SecretName">Pour un service : nom du secret de son client dans le .env.</param>
/// <param name="Permissions"><c>null</c> : pas de droits dans l'hôtel (voyageur, service, agent).</param>
internal sealed record DevPerson(
    string Role, string Realm, string Client, string? Username, string? SecretName,
    string[]? Permissions = null, bool IsOwner = false);

/// <summary>
/// Le petit monde de démonstration : un hôtel (identifiant fixe, le même que
/// dans les outils de la Facturation et des Services du séjour) et les
/// comptes de test du Keycloak d'atoo-infra.
/// </summary>
/// <remarks>Ces données n'existent que sur le poste du développeur.</remarks>
internal static class DevData
{
    public static readonly Guid HotelId = Guid.Parse("6f1d2c3b-4a5e-4f60-8a7b-9c0d1e2f3a4b");

    public static readonly IReadOnlyList<DevPerson> People =
    [
        new("voyageur", "client", "atoo-mobile", "client.test", null),
        new("receptionniste", "business", "atoo-business", "reception.test", null,
            ["reservations.view", "calls.answer", "messages.reply"]),
        new("gerant", "business", "atoo-business", "gerant.test", null, [], IsOwner: true),
        // Agent ATOO du back-office : admis sur les routes du support seulement.
        new("agent", "business", "atoo-backoffice", "admin.test", null),
        // Le propre compte de service de Communication : il n'ouvre rien ici.
        new("communication", "business", "communication-service", null, "KC_SECRET_COMMUNICATION"),
    ];

    public static DevPerson? FindPerson(string role) =>
        People.FirstOrDefault(p => string.Equals(p.Role, role, StringComparison.OrdinalIgnoreCase));
}
