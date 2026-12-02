using Atoo.Communication.Api.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Atoo.Communication.Tests.Security;

/// <summary>
/// Le service refuse de démarrer plutôt que de tourner avec une clé faible.
/// </summary>
/// <remarks>
/// On appelle directement le validateur que l'hôte .NET exécute au
/// démarrage (<see cref="IStartupValidator"/>), sans lancer de serveur.
/// Faire échouer un vrai serveur de test pendant que d'autres tournent en
/// parallèle remonte parfois une autre exception que la vraie cause : le
/// test devenait instable sans que le service soit en faute.
/// </remarks>
public sealed class StartupConfigurationTests
{
    private static void ValidateStartup(string secret)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Atoo:Jwt:Secret"] = secret,
                ["Atoo:Jwt:Issuer"] = "atoo-backend",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAtooAuthentication(configuration);

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IStartupValidator>().Validate();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("trop-court")]
    // 31 octets : un de moins que le minimum de HS256.
    [InlineData("0123456789012345678901234567890")]
    // 15 « é » = 30 octets en UTF-8 : la taille se compte en octets, comme chez Spring.
    [InlineData("ééééééééééééééé")]
    public void Un_secret_absent_ou_trop_court_empeche_le_demarrage(string secret)
    {
        var error = Assert.Throws<OptionsValidationException>(() => ValidateStartup(secret));

        // Le message dit quoi corriger, sans jamais citer le secret lui-même.
        Assert.Contains("Atoo:Jwt:Secret", error.Message, StringComparison.Ordinal);
        if (!string.IsNullOrWhiteSpace(secret))
        {
            Assert.DoesNotContain(secret, error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Un_secret_de_32_octets_suffit()
    {
        ValidateStartup("01234567890123456789012345678901");
    }
}
