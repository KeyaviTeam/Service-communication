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
/// Le canal temps réel : il faut un jeton valide, chacun ne reçoit que ce
/// qui le concerne, et les applications ne peuvent rien y envoyer.
/// </summary>
public sealed class CommunicationHubTests(CommunicationApiFactory factory) : IClassFixture<CommunicationApiFactory>
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Connexion par l'en-tête Authorization (long polling : le serveur de
    /// test ne fait pas de WebSocket, la sécurité est la même).
    /// </summary>
    private HubConnection Connect(string? token, string query = "") =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, AtooAuthentication.RealtimePath + query), options =>
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                if (token is not null)
                {
                    options.AccessTokenProvider = () => Task.FromResult<string?>(token);
                }
            })
            // Comme les applications : les états arrivent en toutes lettres.
            .AddJsonProtocol(json => json.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
            .Build();

    private Task SendToGroupAsync(string group, Guid callId) =>
        factory.Services.GetRequiredService<IHubContext<CommunicationHub>>().Clients.Group(group)
            .SendAsync(CallEvents.StopRinging, new CallStateEvent(callId, CallStatus.Cancelled));

    [Fact]
    public async Task Sans_jeton_la_connexion_est_refusee()
    {
        await using var connection = Connect(token: null);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => connection.StartAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
    }

    [Fact]
    public async Task Un_jeton_falsifie_est_refuse()
    {
        await using var connection = Connect(TestTokens.Sign(TestTokens.ClientClaims(), secret: new string('x', 48)));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => connection.StartAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
    }

    [Fact]
    public async Task Le_jeton_dans_l_URL_est_accepte_pour_le_canal_temps_reel()
    {
        // Les navigateurs ne peuvent pas poser d'en-tête sur un WebSocket :
        // SignalR passe alors le jeton dans l'URL, uniquement pour ce canal.
        await using var connection = Connect(token: null, query: $"?access_token={TestTokens.Client()}");

        await connection.StartAsync();

        Assert.Equal(HubConnectionState.Connected, connection.State);
    }

    [Fact]
    public async Task Le_jeton_dans_l_URL_est_ignore_sur_l_API()
    {
        // Ailleurs, un jeton dans l'URL finirait dans les journaux et
        // l'historique : on ne l'accepte pas.
        using var http = factory.CreateClient();

        var response = await http.GetAsync($"/api/v1/communication/session?access_token={TestTokens.Client()}");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Chaque_employe_ne_recoit_que_ce_qui_lui_est_adresse()
    {
        var (awa, brice) = (Guid.NewGuid(), Guid.NewGuid());
        await using var awaConnection = Connect(TestTokens.Employee(subject: awa.ToString()));
        await using var briceConnection = Connect(TestTokens.Employee(subject: brice.ToString()));
        var awaReceived = new TaskCompletionSource<CallStateEvent>();
        var briceReceived = new TaskCompletionSource<CallStateEvent>();
        awaConnection.On<CallStateEvent>(CallEvents.StopRinging, e => awaReceived.TrySetResult(e));
        briceConnection.On<CallStateEvent>(CallEvents.StopRinging, e => briceReceived.TrySetResult(e));
        await awaConnection.StartAsync();
        await briceConnection.StartAsync();

        var callId = Guid.NewGuid();
        await SendToGroupAsync(HubGroups.Employee(awa), callId);

        Assert.Equal(callId, (await awaReceived.Task.WaitAsync(Patience)).CallId);
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.False(briceReceived.Task.IsCompleted);
    }

    [Fact]
    public async Task Le_voyageur_rejoint_son_groupe_et_pas_celui_d_un_employe()
    {
        var guest = Guid.NewGuid();
        await using var connection = Connect(TestTokens.Client(guest.ToString()));
        var received = new List<Guid>();
        var first = new TaskCompletionSource();
        connection.On<CallStateEvent>(CallEvents.StopRinging, e =>
        {
            lock (received)
            {
                received.Add(e.CallId);
            }
            first.TrySetResult();
        });
        await connection.StartAsync();

        // Même identifiant, mais groupe employé : il ne doit pas l'entendre.
        var forEmployee = Guid.NewGuid();
        var forGuest = Guid.NewGuid();
        await SendToGroupAsync(HubGroups.Employee(guest), forEmployee);
        await SendToGroupAsync(HubGroups.Guest(guest), forGuest);

        await first.Task.WaitAsync(Patience);
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        lock (received)
        {
            Assert.Equal([forGuest], received);
        }
    }

    [Fact]
    public async Task Un_agent_ATOO_ou_un_employe_sans_hotel_est_deconnecte()
    {
        var backoffice = new Dictionary<string, object>(TestTokens.ClientClaims()) { ["principalType"] = "BACKOFFICE" };
        foreach (var token in new[] { TestTokens.Sign(backoffice), TestTokens.Employee(hotelPublicId: null) })
        {
            await using var connection = Connect(token);
            var closed = new TaskCompletionSource();
            connection.Closed += _ =>
            {
                closed.TrySetResult();
                return Task.CompletedTask;
            };

            await connection.StartAsync();

            await closed.Task.WaitAsync(Patience);
            Assert.Equal(HubConnectionState.Disconnected, connection.State);
        }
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
