using Atoo.Communication.Api.Calls;
using Atoo.Communication.Api.Common;
using Atoo.Communication.Api.Diagnostics;
using Atoo.Communication.Api.Messaging;
using Atoo.Communication.Api.Operations;
using Atoo.Communication.Api.Persistence;
using Atoo.Communication.Api.Security;

// Service Communication d'Atoo : appels et messages entre voyageurs, hôtels
// et équipe ATOO. Voir README.md pour le rôle du service et son contrat.

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(kestrel =>
{
    // « Server: Kestrel » n'apprend rien aux clients et renseigne un attaquant.
    kestrel.AddServerHeader = false;

    // Le service n'échange que de petits JSON (appels, textes). Les pièces
    // jointes passeront par un stockage de fichiers, pas par ce service.
    // Une limite basse coupe court aux corps énormes envoyés pour saturer.
    kestrel.Limits.MaxRequestBodySize = 64 * 1024;
});

builder.Services.AddAtooAuthentication(builder.Configuration);
builder.Services.AddAtooCors(builder.Configuration);
builder.Services.AddCommunicationDatabase(builder.Configuration);
builder.Services.AddCommunicationShared(builder.Configuration);
builder.Services.AddCalls(builder.Configuration);
builder.Services.AddMessaging();
builder.Services.AddOperations(builder.Configuration);

var app = builder.Build();

// Identifiant de trace en premier : toutes les lignes de journal de la
// requête le portent, y compris celles des erreurs.
app.UseMiddleware<TraceIdMiddleware>();
// Erreurs au format commun d'Atoo (ApiErrors), jamais de trace de pile. Le
// gestionnaire ci-dessous ne sert que si ApiExceptionHandler n'a pas pu écrire.
app.UseExceptionHandler(new ExceptionHandlerOptions { ExceptionHandler = ApiErrors.WriteForStatusAsync });
// Les réponses sans corps (401, 403, route inconnue…) reçoivent le même format.
app.UseStatusCodePages(context => ApiErrors.WriteForStatusAsync(context.HttpContext));
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseCors();
app.UseAuthentication();
// Entre les deux : le compte est déjà lu dans le jeton vérifié (quota par
// compte), et les requêtes sans jeton valide sont freinées AVANT d'être refusées.
app.UseRateLimiter();
app.UseAuthorization();

// Sondes pour Docker et le reverse proxy : seules routes sans jeton.
app.MapHealthProbes();
app.MapSessionEndpoints();
app.MapCalls();
app.MapMessaging();
app.MapCommunicationHub();

app.Run();

/// <summary>Point d'entrée, rendu visible aux tests d'intégration.</summary>
public partial class Program;
