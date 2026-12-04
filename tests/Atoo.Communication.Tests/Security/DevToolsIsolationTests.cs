using System.Runtime.CompilerServices;

namespace Atoo.Communication.Tests.Security;

/// <summary>
/// Les outils de développement (faux service Réservation, jetons de test)
/// savent fabriquer des jetons : ils ne doivent JAMAIS arriver en production.
/// Ces tests échouent si quelqu'un les y fait entrer par mégarde.
/// </summary>
public sealed class DevToolsIsolationTests
{
    private static readonly string Root = FindRepositoryRoot();

    [Fact]
    public void L_image_Docker_ne_copie_ni_ne_publie_les_outils_de_developpement()
    {
        var dockerfile = File.ReadAllText(Path.Combine(Root, "Dockerfile"));

        Assert.DoesNotContain("tools", dockerfile, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("COPY . ", dockerfile, StringComparison.Ordinal); // copier tout le dépôt les embarquerait
        Assert.DoesNotContain("DevTools", dockerfile, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Le_service_ne_reference_pas_les_outils_de_developpement()
    {
        var project = File.ReadAllText(Path.Combine(Root, "src", "Atoo.Communication.Api", "Atoo.Communication.Api.csproj"));

        Assert.DoesNotContain("DevTools", project, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ProjectReference", project, StringComparison.Ordinal);
    }

    /// <summary>
    /// Cherchée depuis ce fichier source (chemin connu à la compilation) :
    /// marche quel que soit le dossier de sortie des tests.
    /// </summary>
    private static string FindRepositoryRoot([CallerFilePath] string sourceFile = "")
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(sourceFile)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Atoo.Communication.slnx")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new InvalidOperationException("Racine du dépôt introuvable.");
    }
}
