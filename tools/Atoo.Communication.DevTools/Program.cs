using System.Text;
using Atoo.Communication.DevTools;

// Outils de développement du service Communication. Voir le README, section
// « Tester en local sans Spring ».
//
//   secret            crée un secret JWT provisoire (si aucun n'existe)
//   reservation       lance le faux service Réservation (port 8089)
//   jeton <rôle>      affiche un jeton de test (voyageur, receptionniste…)
//   demo [adresse]    joue un scénario complet contre le service lancé

Console.OutputEncoding = Encoding.UTF8;

var command = args.FirstOrDefault()?.ToLowerInvariant();
if (command == "secret")
{
    return DevSecret.CreateProvisional();
}

var secret = DevSecret.Read();
if (command is "reservation" or "jeton" or "demo" && !DevSecret.IsUsable(secret))
{
    Console.WriteLine($"Aucun secret JWT de développement (au moins {DevSecret.MinimumBytes} octets).");
    Console.WriteLine("Lancez d'abord : dotnet run --project tools/Atoo.Communication.DevTools -- secret");
    return 1;
}

switch (command)
{
    case "reservation":
        return await FakeReservationService.RunAsync(args[1..], secret!);

    case "jeton":
        var person = args.Length > 1 ? DevData.FindPerson(args[1]) : null;
        if (person is null)
        {
            Console.WriteLine("Rôle attendu : " + string.Join(", ", DevData.People.Select(p => p.Role)));
            return 1;
        }
        Console.WriteLine(DevTokens.For(person, secret!));
        return 0;

    case "demo":
        return await DemoScenario.RunAsync(args.Length > 1 ? args[1] : "http://localhost:5080", secret!);

    default:
        Console.WriteLine("Commandes : secret | reservation | jeton <rôle> | demo [adresse-du-service]");
        return command is null ? 0 : 1;
}
