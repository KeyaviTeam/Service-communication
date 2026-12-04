using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;

namespace Atoo.Communication.DevTools;

/// <summary>
/// Un séjour complet, de bout en bout, contre le service LANCÉ en local
/// (http://localhost:5080) : vrais jetons Keycloak, vrais messages RabbitMQ,
/// vraie base, vrai canal temps réel. Sert de démonstration et de
/// vérification rapide après un changement.
/// </summary>
/// <remarks>
/// <para>
/// Il passe par l'API publique et le canal temps réel, comme le feront les
/// applications : rien n'est appelé « par derrière ».
/// </para>
/// <para>
/// Chaque étape affiche ce qu'elle fait et le statut HTTP reçu ; la première
/// qui ne donne pas le résultat attendu arrête tout, avec un message clair
/// (le code d'erreur seulement, jamais le corps de la réponse).
/// </para>
/// </remarks>
internal sealed class DevDemo : IAsyncDisposable
{
    private const string Service = "http://localhost:5080";
    private const string Prefix = Service + "/api/v1/communication";

    /// <summary>Le temps qu'un message d'Hébergement soit traité (le premier après un démarrage est le plus lent).</summary>
    private static readonly TimeSpan MessageDelay = TimeSpan.FromSeconds(15);

    /// <summary>Le temps qu'un événement temps réel arrive.</summary>
    private static readonly TimeSpan EventDelay = TimeSpan.FromSeconds(5);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    private readonly List<HubConnection> _hubs = [];

    /// <summary>Événements temps réel reçus, par personne : « qui a été prévenu de quoi ».</summary>
    private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> _events = new();

    public static async Task<int> RunAsync(IReadOnlyDictionary<string, string> env)
    {
        if (!await IsUpAsync())
        {
            Console.WriteLine($"Le service ne répond pas sur {Service}. Lancez-le d'abord : dotnet run --project src/Atoo.Communication.Api");
            return 1;
        }
        await using var demo = new DevDemo();
        await demo.PlayAsync(env);
        Console.WriteLine();
        Console.WriteLine("Démonstration terminée : appels, messages, temps réel et cloisonnement fonctionnent.");
        return 0;
    }

    private async Task PlayAsync(IReadOnlyDictionary<string, string> env)
    {
        var (guestPerson, receptionPerson, managerPerson, agentPerson) =
            (DevData.FindPerson("voyageur")!, DevData.FindPerson("receptionniste")!, DevData.FindPerson("gerant")!, DevData.FindPerson("agent")!);

        Step("1. Droits, jetons et réservation");
        await DevDatabase.GrantAsync(receptionPerson, env, revoke: false);
        await DevDatabase.GrantAsync(managerPerson, env, revoke: false);
        var (guest, reception, manager, agent) = (
            await DevKeycloak.TokenAsync(guestPerson, env), await DevKeycloak.TokenAsync(receptionPerson, env),
            await DevKeycloak.TokenAsync(managerPerson, env), await DevKeycloak.TokenAsync(agentPerson, env));
        var (guestId, receptionId) = (await DevKeycloak.SubjectAsync(guestPerson, env), await DevKeycloak.SubjectAsync(receptionPerson, env));

        var reference = DevMessages.NewReference();
        var stay = $"{Prefix}/client/stays/{reference}";
        Expect("Avant la confirmation : réservation introuvable", await SendAsync(HttpMethod.Get, $"{stay}/conversation", guest), HttpStatusCode.NotFound);
        await DevMessages.ConfirmAsync(reference, guestId, DateOnly.FromDateTime(DateTime.Today), nights: 2, env);
        await DevMessages.CheckInAsync(reference, guestId, "204", env);
        Done($"Réservation {reference} confirmée puis arrivée en chambre 204 (messages publiés).");
        Expect("Le voyageur voit son séjour",
            await UntilAsync(() => SendAsync(HttpMethod.Get, $"{stay}/conversation", guest), r => r.Status == HttpStatusCode.OK),
            HttpStatusCode.OK);

        Step("2. La gérante prépare l'accueil téléphonique");
        var lineId = await GuestEntryLineAsync(manager);
        Expect("La réceptionniste est membre de la ligne « Réception »",
            await SendAsync(HttpMethod.Put, $"{Prefix}/hotel/lines/{lineId}/members", manager, new { employeeIds = new[] { receptionId } }),
            HttpStatusCode.OK);
        var device = await SendAsync(HttpMethod.Post, $"{Prefix}/hotel/devices", manager, new { label = "Poste démo" });
        Expect("Poste « Poste démo » enregistré (secret gardé en mémoire, jamais affiché)", device, HttpStatusCode.Created);
        var deviceId = device.Body.GetProperty("device").GetProperty("id").GetString()!;

        Step("3. La réception prend son service, chacun ouvre le temps réel");
        Expect("Prise de service sur le poste", await SendAsync(HttpMethod.Post, $"{Prefix}/hotel/duty", reception, headers: new()
        {
            ["X-Atoo-Device-Id"] = deviceId,
            ["X-Atoo-Device-Secret"] = device.Body.GetProperty("secret").GetString()!,
        }), HttpStatusCode.OK);
        await ConnectAsync("réception", reception, $"?establishmentId={DevData.HotelId}");
        await ConnectAsync("voyageur", guest, "");

        Step("4. Le voyageur appelle, la réception décroche puis raccroche");
        var availability = await SendAsync(HttpMethod.Get, $"{stay}/call-availability", guest);
        Expect("Appel possible", availability, HttpStatusCode.OK);
        if (!availability.Body.GetProperty("available").GetBoolean())
        {
            throw new DemoFailed($"Appel indisponible : {availability.Body.GetProperty("reason")}.");
        }
        var started = await SendAsync(HttpMethod.Post, $"{stay}/calls", guest);
        Expect("Appel lancé (accès voix LiveKit reçu)", started, HttpStatusCode.Created);
        var callId = started.Body.GetProperty("call").GetProperty("id").GetString()!;
        await WaitForAsync("réception", "CallRinging");
        Expect("La réception décroche", await SendAsync(HttpMethod.Post, $"{Prefix}/hotel/calls/{callId}/answer", reception), HttpStatusCode.OK);
        await WaitForAsync("voyageur", "CallAnswered");
        Expect("La réception raccroche", await SendAsync(HttpMethod.Post, $"{Prefix}/hotel/calls/{callId}/hangup", reception), HttpStatusCode.OK);
        await WaitForAsync("voyageur", "CallEnded");

        Step("5. Le voyageur écrit à l'hôtel, la réception répond");
        var conversationId = (await SendAsync(HttpMethod.Get, $"{stay}/conversation", guest)).Body.GetProperty("id").GetString()!;
        Expect("Message du voyageur", await SendAsync(HttpMethod.Post, $"{Prefix}/client/conversations/{conversationId}/messages", guest,
            new { clientMessageId = Guid.NewGuid(), text = "Bonjour, à quelle heure est le petit-déjeuner ?" }), HttpStatusCode.Created);
        await WaitForAsync("réception", "MessageReceived");
        var inbox = await SendAsync(HttpMethod.Get, $"{Prefix}/hotel/conversations?filter=to-handle", reception);
        Expect("La conversation est « à traiter » chez l'hôtel", inbox, HttpStatusCode.OK);
        if (!inbox.Body.EnumerateArray().Any(c => c.GetProperty("id").GetString() == conversationId))
        {
            throw new DemoFailed("La conversation du voyageur n'apparaît pas « à traiter » chez l'hôtel.");
        }
        Expect("Réponse de la réception", await SendAsync(HttpMethod.Post, $"{Prefix}/hotel/conversations/{conversationId}/messages", reception,
            new { clientMessageId = Guid.NewGuid(), text = "Bonjour, de 6 h 30 à 10 h." }), HttpStatusCode.Created);
        await WaitForAsync("voyageur", "MessageReceived");

        Step("6. Cloisonnement : chacun ne voit que ce qui le concerne");
        Expect("Le support ATOO ne lit pas les échanges voyageur ↔ hôtel",
            await SendAsync(HttpMethod.Get, $"{Prefix}/support/conversations/{conversationId}", agent), HttpStatusCode.NotFound);
        Expect("Un agent ATOO n'entre pas chez l'hôtel", await SendAsync(HttpMethod.Get, $"{Prefix}/hotel/conversations", agent), HttpStatusCode.Forbidden);
        Expect("Un employé n'entre pas chez les voyageurs", await SendAsync(HttpMethod.Get, $"{Prefix}/client/conversations", manager), HttpStatusCode.Forbidden);
        Expect("Le voyageur n'ouvre pas une réservation inconnue",
            await SendAsync(HttpMethod.Get, $"{Prefix}/client/stays/DEMO-INCONNUE/conversation", guest), HttpStatusCode.NotFound);

        Step("7. Départ, puis une autre réservation annulée");
        await DevMessages.CheckOutAsync(reference, guestId, env);
        Done("Départ publié (stay.checked_out).");
        await ExpectCallClosedAsync(stay, guest);
        Expect("Après le départ, on peut encore écrire 7 jours (objet oublié, facture)",
            Require(await SendAsync(HttpMethod.Get, $"{stay}/conversation", guest), r => r.Body.GetProperty("canWrite").GetBoolean(), "envoi fermé"),
            HttpStatusCode.OK);

        // Annulée avant d'avoir eu lieu : la conversation passe en lecture seule.
        var cancelled = DevMessages.NewReference() + "-A";
        var cancelledStay = $"{Prefix}/client/stays/{cancelled}";
        await DevMessages.ConfirmAsync(cancelled, guestId, DateOnly.FromDateTime(DateTime.Today).AddDays(1), nights: 2, env);
        Expect("Deuxième réservation (arrivée demain) confirmée",
            await UntilAsync(() => SendAsync(HttpMethod.Get, $"{cancelledStay}/conversation", guest), r => r.Status == HttpStatusCode.OK),
            HttpStatusCode.OK);
        await DevMessages.CancelAsync(cancelled, guestId, env);
        Done("Annulation publiée (reservation.cancelled).");
        var readOnly = await UntilAsync(() => SendAsync(HttpMethod.Get, $"{cancelledStay}/conversation", guest),
            r => r.Status == HttpStatusCode.OK && !r.Body.GetProperty("canWrite").GetBoolean());
        Expect("Conversation lisible, plus d'envoi",
            Require(readOnly, r => !r.Body.GetProperty("canWrite").GetBoolean(), "on peut encore écrire"), HttpStatusCode.OK);
        await ExpectCallClosedAsync(cancelledStay, guest);

        Step("8. Fin de service");
        Expect("La réception quitte son service", await SendAsync(HttpMethod.Delete, $"{Prefix}/hotel/duty", reception), HttpStatusCode.NoContent);
        Expect("Le poste de démo est révoqué", await SendAsync(HttpMethod.Delete, $"{Prefix}/hotel/devices/{deviceId}", manager), HttpStatusCode.OK);
    }

    /// <summary>Le message est traité quand l'appel n'est plus possible (plage fermée).</summary>
    private static async Task ExpectCallClosedAsync(string stay, string guest)
    {
        var reply = await UntilAsync(() => SendAsync(HttpMethod.Get, $"{stay}/call-availability", guest),
            r => r.Status == HttpStatusCode.OK && r.Body.GetProperty("reason").GetString() == "OUTSIDE_CONTACT_WINDOW");
        Expect("Plus d'appel (OUTSIDE_CONTACT_WINDOW)",
            Require(reply, r => r.Body.GetProperty("reason").GetString() == "OUTSIDE_CONTACT_WINDOW", "appel encore possible"), HttpStatusCode.OK);
    }

    /// <summary>Un 200 ne suffit pas toujours : le contenu doit aussi dire ce qu'on attend.</summary>
    private static Reply Require(Reply reply, Func<Reply, bool> condition, string otherwise) =>
        reply.Status != HttpStatusCode.OK || condition(reply) ? reply : throw new DemoFailed($"Réponse 200, mais {otherwise}.");

    /// <summary>La ligne d'entrée de l'hôtel : réutilisée si la démo a déjà tourné, créée sinon.</summary>
    private static async Task<string> GuestEntryLineAsync(string manager)
    {
        var lines = await SendAsync(HttpMethod.Get, $"{Prefix}/hotel/lines", manager);
        Expect("Lignes de l'hôtel", lines, HttpStatusCode.OK);
        var existing = lines.Body.EnumerateArray().FirstOrDefault(l => l.GetProperty("isGuestEntry").GetBoolean());
        if (existing.ValueKind == JsonValueKind.Object)
        {
            return existing.GetProperty("id").GetString()!;
        }
        var created = await SendAsync(HttpMethod.Post, $"{Prefix}/hotel/lines", manager, new { name = "Réception", isGuestEntry = true, ringTimeoutSeconds = 25 });
        Expect("Ligne « Réception » créée", created, HttpStatusCode.Created);
        return created.Body.GetProperty("id").GetString()!;
    }

    // ------------------------------------------------------------ Temps réel

    /// <summary>Ouvre le canal temps réel d'une personne et note chaque événement reçu.</summary>
    private async Task ConnectAsync(string who, string token, string query)
    {
        var received = _events.GetOrAdd(who, _ => new ConcurrentQueue<string>());
        var hub = new HubConnectionBuilder()
            .WithUrl($"{Service}/hubs/communication{query}", options => options.AccessTokenProvider = () => Task.FromResult<string?>(token))
            .Build();
        foreach (var name in new[] { "CallRinging", "CallStopRinging", "CallAnswered", "CallEnded", "CallMissed", "MessageReceived", "ConversationRead" })
        {
            hub.On<JsonElement>(name, _ => received.Enqueue(name));
        }
        await hub.StartAsync();
        _hubs.Add(hub);
        Done($"Temps réel ouvert : {who}.");
    }

    private async Task WaitForAsync(string who, string eventName)
    {
        var received = _events.GetOrAdd(who, _ => new ConcurrentQueue<string>());
        var deadline = DateTime.UtcNow + EventDelay;
        while (!received.Contains(eventName))
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new DemoFailed($"{who} n'a pas reçu « {eventName} » en {EventDelay.TotalSeconds} s.");
            }
            await Task.Delay(50);
        }
        Done($"Temps réel : {who} a reçu « {eventName} ».");
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var hub in _hubs)
        {
            await hub.DisposeAsync();
        }
    }

    // ------------------------------------------------------------ HTTP

    private sealed record Reply(HttpStatusCode Status, JsonElement Body, string? Code);

    private sealed class DemoFailed(string message) : Exception(message);

    /// <summary>Un appel au service ; le corps d'une erreur ne sert qu'à lire son <c>code</c>.</summary>
    private static async Task<Reply> SendAsync(
        HttpMethod method, string url, string token, object? body = null, Dictionary<string, string>? headers = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (url.StartsWith($"{Prefix}/hotel", StringComparison.Ordinal))
        {
            request.Headers.Add("X-Establishment-Id", DevData.HotelId.ToString());
        }
        foreach (var (name, value) in headers ?? [])
        {
            request.Headers.Add(name, value);
        }
        using var response = await Http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var json = text.Length > 0 ? JsonDocument.Parse(text).RootElement.Clone() : default;
        var code = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("code", out var c) ? c.GetString() : null;
        return new Reply(response.StatusCode, json, code);
    }

    /// <summary>Réessaie tant que le message n'a pas été traité (comme le ferait l'appli : « réessayer »).</summary>
    private static async Task<Reply> UntilAsync(Func<Task<Reply>> call, Func<Reply, bool> done)
    {
        var deadline = DateTime.UtcNow + MessageDelay;
        while (true)
        {
            var reply = await call();
            if (done(reply) || DateTime.UtcNow > deadline)
            {
                return reply;
            }
            await Task.Delay(500);
        }
    }

    private static void Step(string text)
    {
        Console.WriteLine();
        Console.WriteLine(text);
    }

    private static void Done(string text) => Console.WriteLine($"  ok {text}");

    private static void Expect(string text, Reply reply, HttpStatusCode expected)
    {
        var detail = reply.Code is null ? "" : $" {reply.Code}";
        Console.WriteLine($"  {(reply.Status == expected ? "ok" : "!!")} {text} -> {(int)reply.Status}{detail}");
        if (reply.Status != expected)
        {
            throw new DemoFailed($"Attendu {(int)expected}, reçu {(int)reply.Status}{detail}.");
        }
    }

    private static async Task<bool> IsUpAsync()
    {
        try
        {
            return (await Http.GetAsync($"{Service}/health/live")).IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    /// <summary>Pour que Program.cs arrête proprement la démo sur une étape ratée.</summary>
    public static bool IsDemoFailure(Exception error) => error is DemoFailed;
}
