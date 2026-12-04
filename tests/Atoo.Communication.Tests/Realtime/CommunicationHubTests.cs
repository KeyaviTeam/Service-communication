using System.Net;
using System.Text.Json.Serialization;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Calls.Realtime;
using Atoo.Communication.Api.Realtime;
using Atoo.Communication.Api.Security;
using Atoo.Communication.Tests.Support;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Atoo.Communication.Tests.Realtime;

/// <summary>
/// Le canal temps réel : il faut un jeton valide, un employé doit avoir les
/// droits sur l'hôtel qu'il désigne, chacun ne reçoit que ce qui le concerne,
/// et les applications ne peuvent rien y envoyer.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class CommunicationHubTests(PostgresFixture database) : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    /// <summary>Vraie base : les droits d'un employé sur l'hôtel désigné y sont lus.</summary>
    private readonly CallsApi _api = new(database);

    public void Dispose() => _api.Dispose();

    /// <summary>
    /// Connexion par l'en-tête Authorization (long polling : le serveur de
    /// test ne fait pas de WebSocket, la sécurité est la même).
    /// </summary>
    private HubConnection Connect(string? token, string query = "") =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(_api.Server.BaseAddress, KeycloakAuthentication.RealtimePath + query), options =>
            {
                options.HttpMessageHandlerFactory = _ => _api.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                if (token is not null)
                {
                    options.AccessTokenProvider = () => Task.FromResult<string?>(token);
                }
            })
            // Comme les applications : les états arrivent en toutes lettres.
            .AddJsonProtocol(json => json.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
            .Build();

    /// <summary>
    /// Connexion d'un employé : ses droits enregistrés, l'hôtel dans l'URL,
    /// comme le fait un navigateur (pas d'en-tête possible sur un WebSocket).
    /// </summary>
    private HubConnection ConnectStaff(TestStaff staff, string? hotelInUrl = null)
    {
        _api.Grant(staff);
        var hotel = hotelInUrl ?? staff.Hotel;
        return Connect(staff.Token, hotel is null ? "" : $"?establishmentId={hotel}");
    }

    private static TestStaff Employee(Guid? hotel, Guid subject, string[]? permissions = null, bool isOwner = false) =>
        TestTokens.Employee(hotel?.ToString(), permissions, isOwner, subject.ToString());

    private Task SendToGroupAsync(string group, Guid callId) =>
        _api.Services.GetRequiredService<IHubContext<CommunicationHub>>().Clients.Group(group)
            .SendAsync(CallEvents.StopRinging, new CallStateEvent(callId, CallStatus.Cancelled));

    /// <summary>Les identifiants d'appel reçus par une connexion.</summary>
    private sealed class Inbox
    {
        private readonly List<Guid> _received = [];

        public Inbox(HubConnection connection) => connection.On<CallStateEvent>(CallEvents.StopRinging, e =>
        {
            lock (_received)
            {
                _received.Add(e.CallId);
            }
        });

        public bool Has(Guid callId)
        {
            lock (_received)
            {
                return _received.Contains(callId);
            }
        }

        public bool IsEmpty
        {
            get { lock (_received) { return _received.Count == 0; } }
        }

        public async Task WaitForAsync(Guid callId)
        {
            var deadline = DateTime.UtcNow + Patience;
            while (!Has(callId))
            {
                Assert.True(DateTime.UtcNow < deadline, "Événement attendu non reçu à temps.");
                await Task.Delay(50);
            }
        }
    }

    /// <summary>
    /// SignalR répond au client AVANT d'avoir fini <c>OnConnectedAsync</c>
    /// (l'entrée dans les groupes) : un envoi juste après <c>StartAsync</c>
    /// peut partir trop tôt. On envoie des sondes au groupe jusqu'à ce que la
    /// connexion en reçoive une : elle est alors dans ses groupes.
    /// </summary>
    private async Task WarmUpAsync(string group, Inbox target)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (target.IsEmpty)
        {
            Assert.True(DateTime.UtcNow < deadline, "Connexion jamais prête.");
            await SendToGroupAsync(group, Guid.NewGuid());
            await Task.Delay(50);
        }
    }

    private static async Task AssertRefusedAsync(HubConnection connection, HttpStatusCode expected)
    {
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => connection.StartAsync());
        Assert.Equal(expected, error.StatusCode);
    }

    [Fact]
    public async Task Sans_jeton_la_connexion_est_refusee()
    {
        await using var connection = Connect(token: null);

        await AssertRefusedAsync(connection, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Un_jeton_falsifie_est_refuse()
    {
        await using var connection = Connect(TestTokens.Sign(TestTokens.GuestClaims(), TestTokens.UnknownKey));

        await AssertRefusedAsync(connection, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Le_jeton_dans_l_URL_est_accepte_pour_le_canal_temps_reel_seulement()
    {
        // Les navigateurs ne peuvent pas poser d'en-tête sur un WebSocket :
        // SignalR passe alors le jeton dans l'URL, uniquement pour ce canal.
        await using var connection = Connect(token: null, query: $"?access_token={TestTokens.Client()}");
        await connection.StartAsync();
        Assert.Equal(HubConnectionState.Connected, connection.State);

        // Ailleurs, un jeton dans l'URL finirait dans les journaux : refusé.
        using var http = _api.CreateClient();
        var response = await http.GetAsync($"/api/v1/communication/session?access_token={TestTokens.Client()}");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Chaque_employe_ne_recoit_que_ses_appels_et_seulement_pour_l_hotel_designe()
    {
        var (hotel, otherHotel, awa, brice) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using var awaConnection = ConnectStaff(Employee(hotel, awa));
        await using var briceConnection = ConnectStaff(Employee(hotel, brice));
        // Awa travaille aussi dans un autre hôtel, connectée pour celui-là ailleurs.
        await using var awaElsewhere = ConnectStaff(Employee(otherHotel, awa));
        var toAwa = new Inbox(awaConnection);
        var toBrice = new Inbox(briceConnection);
        var toAwaElsewhere = new Inbox(awaElsewhere);
        foreach (var connection in new[] { awaConnection, briceConnection, awaElsewhere })
        {
            await connection.StartAsync();
        }
        await WarmUpAsync(HubGroups.Employee(hotel, awa), toAwa);
        await WarmUpAsync(HubGroups.Employee(otherHotel, awa), toAwaElsewhere);

        var callId = Guid.NewGuid();
        await SendToGroupAsync(HubGroups.Employee(hotel, awa), callId);

        await toAwa.WaitForAsync(callId);
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.True(toBrice.IsEmpty);
        Assert.False(toAwaElsewhere.Has(callId));
    }

    [Fact]
    public async Task Le_voyageur_rejoint_son_groupe_et_pas_celui_d_un_employe()
    {
        var guest = Guid.NewGuid();
        await using var connection = Connect(TestTokens.Client(guest.ToString()));
        var inbox = new Inbox(connection);
        await connection.StartAsync();
        await WarmUpAsync(HubGroups.Guest(guest), inbox);

        // Même identifiant, mais groupe employé : il ne doit pas l'entendre.
        var forEmployee = Guid.NewGuid();
        await SendToGroupAsync(HubGroups.Employee(Guid.Parse(TestTokens.HotelPublicId), guest), forEmployee);
        var forGuest = Guid.NewGuid();
        await SendToGroupAsync(HubGroups.Guest(guest), forGuest);

        await inbox.WaitForAsync(forGuest);
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.False(inbox.Has(forEmployee));
    }

    [Fact]
    public async Task Un_agent_ATOO_rejoint_le_support_et_rien_d_autre()
    {
        await using var connection = Connect(TestTokens.AtooAgent());
        var inbox = new Inbox(connection);
        await connection.StartAsync();
        await WarmUpAsync(HubGroups.AtooSupport, inbox);

        var forHotel = Guid.NewGuid();
        await SendToGroupAsync(HubGroups.HotelMessages(Guid.Parse(TestTokens.HotelPublicId)), forHotel);
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.False(inbox.Has(forHotel));
    }

    [Fact]
    public async Task Un_compte_de_service_n_ouvre_pas_le_canal()
    {
        await using var connection = Connect(TestTokens.Service("communication-service"));

        await AssertRefusedAsync(connection, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Un_employe_sans_hotel_designe_n_ouvre_pas_le_canal()
    {
        await using var connection = ConnectStaff(Employee(hotel: null, Guid.NewGuid(), isOwner: true));

        await AssertRefusedAsync(connection, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Un_employe_qui_ne_decroche_ni_ne_repond_n_ouvre_pas_le_canal()
    {
        // Un gestionnaire des lignes seulement : rien à recevoir en direct.
        await using var connection = ConnectStaff(Employee(Guid.NewGuid(), Guid.NewGuid(), permissions: ["calls.manage"]));

        await AssertRefusedAsync(connection, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Un_proprietaire_qui_designe_l_hotel_d_un_autre_n_ouvre_pas_le_canal()
    {
        await using var connection = ConnectStaff(Employee(Guid.NewGuid(), Guid.NewGuid(), isOwner: true), hotelInUrl: Guid.NewGuid().ToString());

        await AssertRefusedAsync(connection, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Les_applications_ne_peuvent_rien_invoquer_sur_le_canal()
    {
        await using var connection = Connect(TestTokens.Client());
        await connection.StartAsync();

        await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("OnConnectedAsync"));
        await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("SendAsync", "CallAnswered", "x"));
    }
}
