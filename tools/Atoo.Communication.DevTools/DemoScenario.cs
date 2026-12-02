using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;

namespace Atoo.Communication.DevTools;

/// <summary>
/// Un scénario complet, joué contre le service lancé en local : l'hôtel se
/// configure, le voyageur appelle, la réception décroche, ils s'écrivent, et
/// on vérifie au passage qu'un intrus ne voit rien. Chaque étape s'affiche.
/// </summary>
/// <remarks>
/// Il passe par l'API publique et le canal temps réel, comme le feront les
/// applications : rien n'est appelé « par derrière ».
/// </remarks>
internal sealed class DemoScenario(string serviceUrl, string secret) : IDisposable
{
    private const string Api = "/api/v1/communication";
    private const string Reference = "DEMO-SEJOUR";
    private static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(5);

    private readonly List<HttpClient> _clients = [];
    private readonly List<HubConnection> _hubs = [];

    /// <summary>Événements temps réel reçus, par personne : « qui a été prévenu de quoi ».</summary>
    private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> _events = new();

    public static async Task<int> RunAsync(string serviceUrl, string secret)
    {
        using var demo = new DemoScenario(serviceUrl, secret);
        try
        {
            await demo.PlayAsync();
            Console.WriteLine();
            Console.WriteLine("✔ Démonstration réussie : appels, messages, temps réel et cloisonnement fonctionnent.");
            return 0;
        }
        catch (DemoFailure failure)
        {
            Console.WriteLine($"✘ {failure.Message}");
            return 1;
        }
        catch (HttpRequestException error)
        {
            Console.WriteLine($"✘ Service injoignable sur {serviceUrl} : est-il lancé ? ({error.Message})");
            return 1;
        }
        finally
        {
            await demo.DisconnectAsync();
        }
    }

    private async Task PlayAsync()
    {
        var guest = Client(DevData.Guest);
        var receptionist = Client(DevData.Receptionist);
        var manager = Client(DevData.Manager);

        Step("1. La gérante prépare l'accueil téléphonique");
        var lineId = await GuestEntryLineAsync(manager);
        await ExpectAsync(manager.PutAsJsonAsync($"{Api}/hotel/lines/{lineId}/members",
            new { employeeIds = new[] { DevData.Receptionist.Id } }), HttpStatusCode.OK);
        Done($"Ligne « Réception » prête, {DevData.Receptionist.Name} en est membre.");

        var device = await ReadAsync(await ExpectAsync(manager.PostAsJsonAsync($"{Api}/hotel/devices",
            new { label = "Poste démo" }), HttpStatusCode.Created));
        var deviceId = device.GetProperty("device").GetProperty("id").GetString()!;
        Done("Poste « Poste démo » enregistré (son secret n'est montré qu'une fois, ici gardé en mémoire).");

        Step("2. Koffi prend son service sur ce poste, et tout le monde se connecte au temps réel");
        using (var duty = new HttpRequestMessage(HttpMethod.Post, $"{Api}/hotel/duty"))
        {
            duty.Headers.Add("X-Atoo-Device-Id", deviceId);
            duty.Headers.Add("X-Atoo-Device-Secret", device.GetProperty("secret").GetString());
            await ExpectAsync(receptionist.SendAsync(duty), HttpStatusCode.OK);
        }
        Done("Koffi est de service.");
        await ConnectAsync(DevData.Receptionist);
        await ConnectAsync(DevData.Guest);
        Done("Canal temps réel ouvert pour Koffi et pour Awa.");

        Step("3. Awa appelle la réception depuis sa réservation");
        var availability = await ReadAsync(await ExpectAsync(
            guest.GetAsync($"{Api}/client/stays/{Reference}/call-availability"), HttpStatusCode.OK));
        if (!availability.GetProperty("available").GetBoolean())
        {
            throw new DemoFailure($"Appel indisponible : {availability.GetProperty("reason")}. " +
                "Le faux service Réservation tourne-t-il (commande « reservation ») ?");
        }
        var started = await ReadAsync(await ExpectAsync(
            guest.PostAsync($"{Api}/client/stays/{Reference}/calls", null), HttpStatusCode.Created));
        var callId = started.GetProperty("call").GetProperty("id").GetString()!;
        Done($"Appel lancé ; accès voix LiveKit reçu pour la salle {started.GetProperty("media").GetProperty("room")}.");
        await WaitForEventAsync(DevData.Receptionist, "CallRinging");

        Step("4. Koffi décroche, puis raccroche");
        var answered = await ReadAsync(await ExpectAsync(
            receptionist.PostAsync($"{Api}/hotel/calls/{callId}/answer", null), HttpStatusCode.OK));
        Done($"Décroché ; Koffi reçoit son propre accès voix ({answered.GetProperty("media").GetProperty("url")}).");
        await WaitForEventAsync(DevData.Guest, "CallAnswered");
        await ExpectAsync(receptionist.PostAsync($"{Api}/hotel/calls/{callId}/hangup", null), HttpStatusCode.OK);
        await WaitForEventAsync(DevData.Guest, "CallEnded");

        Step("5. Awa écrit à l'hôtel, Koffi répond");
        var conversation = await ReadAsync(await ExpectAsync(
            guest.GetAsync($"{Api}/client/stays/{Reference}/conversation"), HttpStatusCode.OK));
        var conversationId = conversation.GetProperty("id").GetString()!;
        await ExpectAsync(guest.PostAsJsonAsync($"{Api}/client/conversations/{conversationId}/messages",
            new { clientMessageId = Guid.NewGuid(), text = "Bonjour, à quelle heure est le petit-déjeuner ?" }), HttpStatusCode.Created);
        Done("Message d'Awa envoyé.");
        await WaitForEventAsync(DevData.Receptionist, "MessageReceived");

        var inbox = await ReadAsync(await ExpectAsync(
            receptionist.GetAsync($"{Api}/hotel/conversations?filter=to-handle"), HttpStatusCode.OK));
        if (!inbox.EnumerateArray().Any(c => c.GetProperty("id").GetString() == conversationId))
        {
            throw new DemoFailure("La conversation d'Awa n'apparaît pas « à traiter » chez l'hôtel.");
        }
        Done("La conversation est « à traiter » dans la boîte de l'hôtel.");

        await ExpectAsync(receptionist.PostAsJsonAsync($"{Api}/hotel/conversations/{conversationId}/messages",
            new { clientMessageId = Guid.NewGuid(), text = "Bonjour Awa, de 6 h 30 à 10 h." }), HttpStatusCode.Created);
        Done("Réponse de Koffi envoyée.");
        await WaitForEventAsync(DevData.Guest, "MessageReceived");

        Step("6. Cloisonnement : chacun ne voit que ce qui le concerne");
        await ExpectAsync(Client(DevData.OtherGuest).GetAsync($"{Api}/client/conversations/{conversationId}"), HttpStatusCode.NotFound);
        Done("Un autre voyageur : conversation introuvable (404).");
        await ExpectAsync(Client(DevData.Agent).GetAsync($"{Api}/support/conversations/{conversationId}"), HttpStatusCode.NotFound);
        Done("Le support ATOO ne lit pas les échanges voyageur ↔ hôtel (404).");
        await ExpectAsync(Client(DevData.Housekeeping).GetAsync($"{Api}/hotel/conversations"), HttpStatusCode.Forbidden);
        Done("Un employé sans « messages.reply » : refusé (403).");
        await ExpectAsync(guest.GetAsync($"{Api}/client/stays/DEMO-AUTRE/conversation"), HttpStatusCode.NotFound);
        Done("Awa n'ouvre pas la réservation de quelqu'un d'autre (404).");

        Step("7. Fin de service, poste retiré");
        await ExpectAsync(receptionist.DeleteAsync($"{Api}/hotel/duty"), HttpStatusCode.NoContent);
        // Le contrat renvoie le poste révoqué (avec sa date de révocation).
        await ExpectAsync(manager.DeleteAsync($"{Api}/hotel/devices/{deviceId}"), HttpStatusCode.OK);
        Done("Koffi n'est plus de service, le poste de démo est révoqué.");
    }

    /// <summary>La ligne d'entrée de l'hôtel : réutilisée si la démo a déjà tourné, créée sinon.</summary>
    private static async Task<string> GuestEntryLineAsync(HttpClient manager)
    {
        var lines = await ReadAsync(await ExpectAsync(manager.GetAsync($"{Api}/hotel/lines"), HttpStatusCode.OK));
        var existing = lines.EnumerateArray().FirstOrDefault(l => l.GetProperty("isGuestEntry").GetBoolean());
        if (existing.ValueKind == JsonValueKind.Object)
        {
            return existing.GetProperty("id").GetString()!;
        }

        var created = await ReadAsync(await ExpectAsync(manager.PostAsJsonAsync($"{Api}/hotel/lines",
            new { name = "Réception", isGuestEntry = true, ringTimeoutSeconds = 25 }), HttpStatusCode.Created));
        return created.GetProperty("id").GetString()!;
    }

    private HttpClient Client(DevPerson person)
    {
        var client = new HttpClient { BaseAddress = new Uri(serviceUrl) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", DevTokens.For(person, secret));
        _clients.Add(client);
        return client;
    }

    /// <summary>Ouvre le canal temps réel d'une personne et note chaque événement reçu.</summary>
    private async Task ConnectAsync(DevPerson person)
    {
        var received = _events.GetOrAdd(person.Role, _ => new ConcurrentQueue<string>());
        var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(new Uri(serviceUrl), "/hubs/communication"),
                options => options.AccessTokenProvider = () => Task.FromResult<string?>(DevTokens.For(person, secret)))
            .Build();

        foreach (var name in new[] { "CallRinging", "CallStopRinging", "CallAnswered", "CallEnded", "CallMissed", "MessageReceived", "ConversationRead" })
        {
            hub.On<JsonElement>(name, _ => received.Enqueue(name));
        }
        await hub.StartAsync();
        _hubs.Add(hub);
    }

    private async Task WaitForEventAsync(DevPerson person, string eventName)
    {
        var received = _events.GetOrAdd(person.Role, _ => new ConcurrentQueue<string>());
        var deadline = DateTime.UtcNow + EventTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (received.Contains(eventName))
            {
                Done($"Temps réel : {person.Name} a reçu « {eventName} ».");
                return;
            }
            await Task.Delay(50);
        }
        throw new DemoFailure($"{person.Name} n'a pas reçu « {eventName} » en {EventTimeout.TotalSeconds} s.");
    }

    private static async Task<HttpResponseMessage> ExpectAsync(Task<HttpResponseMessage> sending, HttpStatusCode expected)
    {
        var response = await sending;
        if (response.StatusCode != expected)
        {
            var body = await response.Content.ReadAsStringAsync();
            throw new DemoFailure(
                $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.PathAndQuery} : " +
                $"attendu {(int)expected}, reçu {(int)response.StatusCode}. {body}");
        }
        return response;
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    private static void Step(string title)
    {
        Console.WriteLine();
        Console.WriteLine(title);
    }

    private static void Done(string line) => Console.WriteLine($"   ✔ {line}");

    private async Task DisconnectAsync()
    {
        foreach (var hub in _hubs)
        {
            await hub.DisposeAsync();
        }
    }

    public void Dispose()
    {
        _clients.ForEach(c => c.Dispose());
    }

    /// <summary>Une étape n'a pas donné le résultat attendu : la démo s'arrête et dit laquelle.</summary>
    private sealed class DemoFailure(string message) : Exception(message);
}
