using System.Globalization;
using System.Text;
using Atoo.Communication.DevTools;

// Outils de développement du service Communication, branchés sur l'infra
// commune locale (atoo-infra). Voir le README, section « Outils de développement ».
//
//   secrets                    écrit la connexion à la base et le mot de passe RabbitMQ
//   migrer                     crée ou met à jour les tables (compte communication_flyway)
//   droits <rôle> [-r]         donne (ou retire avec -r) ses droits à un employé de test
//   jeton <rôle>               affiche un vrai jeton du Keycloak local
//   reservation [jours]        réservation confirmée du voyageur de test (arrivée dans N jours, 0 par défaut)
//   arrivee <référence> [chambre]
//                              il arrive (message stay.checked_in)
//   depart <référence>         il repart (message stay.checked_out)
//   annuler <référence>        la réservation est annulée (message reservation.cancelled)
//   demo                       appels, messages et temps réel contre le service lancé en local

Console.OutputEncoding = Encoding.UTF8;

const string Usage =
    "Commandes : secrets | migrer | droits <rôle> [-r] | jeton <rôle> | reservation [jours] "
    + "| arrivee <référence> [chambre] | depart <référence> | annuler <référence> | demo";
const string Tool = "dotnet run --project tools/Atoo.Communication.DevTools --";

var command = args.FirstOrDefault()?.ToLowerInvariant();
if (command is not ("secrets" or "migrer" or "droits" or "jeton" or "reservation" or "arrivee" or "depart" or "annuler" or "demo"))
{
    Console.WriteLine(Usage);
    return command is null ? 0 : 1;
}

// Les commandes qui visent une réservation existante : la référence est
// vérifiée avant toute connexion (elle part dans un message).
if (command is "arrivee" or "depart" or "annuler" && (args.Length < 2 || !IsReference(args[1])))
{
    Console.WriteLine("Référence attendue (affichée par « reservation ») : lettres, chiffres, « - » et « _ ».");
    return 1;
}

var env = DevInfra.ReadEnv();
if (env is null)
{
    return 1;
}

try
{
    switch (command)
    {
        case "secrets":
            return DevSecrets.Write(env);

        case "migrer":
            return DevInfra.Migrate(env);

        case "droits":
            var employee = args.Length > 1 ? DevData.FindPerson(args[1]) : null;
            if (employee?.Permissions is null)
            {
                Console.WriteLine("Rôle attendu : " + string.Join(", ", DevData.People.Where(p => p.Permissions is not null).Select(p => p.Role)));
                return 1;
            }
            return await DevDatabase.GrantAsync(employee, env, revoke: args.Contains("-r"));

        case "reservation":
        {
            var days = 0;
            if (args.Length > 1 && !(int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out days) && days <= 365))
            {
                Console.WriteLine("Nombre de jours avant l'arrivée attendu (0 à 365).");
                return 1;
            }
            var reference = DevMessages.NewReference();
            var checkIn = DateOnly.FromDateTime(DateTime.Today).AddDays(days);
            await DevMessages.ConfirmAsync(reference, await GuestAsync(), checkIn, nights: 2, env);
            Console.WriteLine($"Réservation confirmée publiée : {reference}, arrivée le {checkIn:dd/MM/yyyy}, voyageur client.test.");
            Console.WriteLine($"Suite : {Tool} arrivee {reference} | depart {reference} | annuler {reference}");
            return 0;
        }

        case "arrivee":
        {
            var room = args.Length > 2 ? args[2] : "204";
            await DevMessages.CheckInAsync(args[1], await GuestAsync(), room, env);
            Console.WriteLine($"Arrivée publiée : {args[1]}, chambre {room}.");
            return 0;
        }

        case "depart":
            await DevMessages.CheckOutAsync(args[1], await GuestAsync(), env);
            Console.WriteLine($"Départ publié : {args[1]} (plus d'appel, conversation ouverte 7 jours).");
            return 0;

        case "annuler":
            await DevMessages.CancelAsync(args[1], await GuestAsync(), env);
            Console.WriteLine($"Annulation publiée : {args[1]} (plus d'appel, conversation en lecture seule).");
            return 0;

        case "demo":
            return await DevDemo.RunAsync(env);

        default: // jeton
            var person = args.Length > 1 ? DevData.FindPerson(args[1]) : null;
            if (person is null)
            {
                Console.WriteLine("Rôle attendu : " + string.Join(", ", DevData.People.Select(p => p.Role)));
                return 1;
            }
            // Le jeton seul sur la sortie : utilisable tel quel dans un script.
            // Il expire en 15 minutes (réglage des realms d'atoo-infra).
            Console.WriteLine(await DevKeycloak.TokenAsync(person, env));
            return 0;
    }
}
catch (Exception error) when (error is InvalidOperationException or FormatException or HttpRequestException or Npgsql.NpgsqlException
    || DevDemo.IsDemoFailure(error))
{
    // Messages sans secret : noms de variables, codes d'erreur Keycloak, RabbitMQ ou PostgreSQL.
    Console.WriteLine(error.Message);
    return 1;
}

// Le compte Keycloak du voyageur de test : c'est lui que la réservation désigne.
async Task<Guid> GuestAsync() => await DevKeycloak.SubjectAsync(DevData.FindPerson("voyageur")!, env);

static bool IsReference(string value) =>
    value.Length is > 0 and <= 64 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
