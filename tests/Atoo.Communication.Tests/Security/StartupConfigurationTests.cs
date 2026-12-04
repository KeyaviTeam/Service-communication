using Atoo.Communication.Api.Common;
using Atoo.Communication.Api.Operations;
using Atoo.Communication.Api.Security;
using Atoo.Communication.Tests.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Atoo.Communication.Tests.Security;

/// <summary>
/// Une configuration Keycloak ou RabbitMQ incohérente empêche le démarrage :
/// mieux vaut un service arrêté qu'une porte entrouverte.
/// </summary>
/// <remarks>
/// On appelle directement le validateur que l'hôte .NET exécute au
/// démarrage (<see cref="IStartupValidator"/>), sans lancer de serveur.
/// Faire échouer un vrai serveur de test pendant que d'autres tournent en
/// parallèle remonte parfois une autre exception que la vraie cause.
/// </remarks>
public sealed class StartupConfigurationTests
{
    private static void ValidateStartup(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Atoo:Keycloak:BusinessIssuer"] = TestTokens.BusinessIssuer,
                ["Atoo:Keycloak:ClientIssuer"] = TestTokens.ClientIssuer,
                ["RabbitMq:Host"] = "rabbitmq.atoo.test",
                ["RabbitMq:VirtualHost"] = "atoo",
                ["RabbitMq:Password"] = "mot-de-passe-de-test",
            }.Concat(settings).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value))
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMetrics();
        services.AddSingleton<CommunicationMetrics>();
        services.AddAtooAuthentication(configuration);
        services.AddCommunicationShared(configuration);

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IStartupValidator>().Validate();
    }

    [Fact]
    public void Une_configuration_correcte_demarre()
    {
        ValidateStartup([]);
    }

    [Theory]
    [InlineData("Atoo:Keycloak:BusinessIssuer", "")]
    [InlineData("Atoo:Keycloak:ClientIssuer", "")]
    [InlineData("Atoo:Keycloak:BusinessIssuer", "pas-une-adresse")]
    [InlineData("Atoo:Keycloak:BusinessIssuer", "ftp://keycloak.atoo.test/realms/business")]
    // Sans « /realms/… », ce n'est pas l'adresse d'un realm.
    [InlineData("Atoo:Keycloak:BusinessIssuer", "https://keycloak.atoo.test")]
    // Un « / » final change l'émetteur : tous les jetons seraient refusés.
    [InlineData("Atoo:Keycloak:BusinessIssuer", "https://keycloak.atoo.test/realms/business/")]
    // Les deux realms confondus : un voyageur passerait pour du personnel.
    [InlineData("Atoo:Keycloak:ClientIssuer", TestTokens.BusinessIssuer)]
    public void Une_adresse_de_realm_invalide_empeche_le_demarrage(string key, string value)
    {
        var error = Assert.Throws<OptionsValidationException>(() => ValidateStartup(new() { [key] = value }));

        Assert.Contains("Atoo:Keycloak", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Un_realm_en_HTTP_empeche_le_demarrage_hors_developpement_local()
    {
        // Clés du realm lisibles et modifiables en chemin : refus net au démarrage.
        Assert.Throws<OptionsValidationException>(() =>
            ValidateStartup(new() { ["Atoo:Keycloak:BusinessIssuer"] = "http://keycloak.atoo.test/realms/business" }));
    }

    [Fact]
    public void Un_realm_en_HTTP_est_accepte_quand_le_developpement_local_le_demande()
    {
        ValidateStartup(new()
        {
            ["Atoo:Keycloak:RequireHttpsMetadata"] = "false",
            ["Atoo:Keycloak:BusinessIssuer"] = "http://localhost:8180/realms/business",
            ["Atoo:Keycloak:ClientIssuer"] = "http://localhost:8180/realms/client",
        });
    }

    [Theory]
    [InlineData("Atoo:Keycloak:StaffApplications:0", "")]
    [InlineData("Atoo:Keycloak:GuestApplications:0", " ")]
    [InlineData("Atoo:Keycloak:AgentApplications:0", "")]
    // Une même application ne peut pas ouvrir le personnel ET le support ATOO.
    [InlineData("Atoo:Keycloak:AgentApplications:0", "atoo-business")]
    public void Une_application_sans_nom_empeche_le_demarrage(string key, string value)
    {
        Assert.Throws<OptionsValidationException>(() => ValidateStartup(new() { [key] = value }));
    }

    [Theory]
    [InlineData("RabbitMq:Host", "")]
    [InlineData("RabbitMq:VirtualHost", "")]
    [InlineData("RabbitMq:Password", "")]
    [InlineData("RabbitMq:Port", "0")]
    [InlineData("RabbitMq:Prefetch", "500")]
    // Une file d'un autre service : ses messages ne sont pas pour nous.
    [InlineData("RabbitMq:Queues:0", "sejour.reservation-events")]
    public void Une_connexion_RabbitMQ_incomplete_empeche_le_demarrage(string key, string value)
    {
        var error = Assert.Throws<OptionsValidationException>(() => ValidateStartup(new() { [key] = value }));

        Assert.Contains("RabbitMq", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("mot-de-passe-de-test", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Sans_RabbitMQ_active_la_connexion_n_est_pas_exigee()
    {
        ValidateStartup(new() { ["RabbitMq:Enabled"] = "false", ["RabbitMq:Host"] = "", ["RabbitMq:Password"] = "" });
    }

    [Theory]
    [InlineData("")]
    [InlineData("Mars/Olympus")]
    public void Un_fuseau_des_hotels_inconnu_empeche_le_demarrage(string zone)
    {
        // Un fuseau faux décalerait « aujourd'hui » pour tous les hôtels :
        // des appels refusés la veille de l'arrivée, ou permis le lendemain du départ.
        var error = Assert.Throws<OptionsValidationException>(() => ValidateStartup(new() { ["Stays:DefaultTimeZone"] = zone }));

        Assert.Contains("Stays:DefaultTimeZone", error.Message, StringComparison.Ordinal);
    }
}
