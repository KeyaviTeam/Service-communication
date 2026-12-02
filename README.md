# Atoo — service Communication

Appels et messages dans l'application, entre voyageurs, hôtels et équipe ATOO.
Il remplace WhatsApp et le téléphone classique dans l'écran « Mon séjour ».

| | |
| --- | --- |
| Langage | C# / .NET 10 (LTS, supporté jusqu'en novembre 2028) |
| Appelé par | Atoo Client (mobile), Atoo Business (web), back-office, autres services |
| Identité | jetons d'accès émis par le backend Spring (`atoo-backend`) |
| Voix | LiveKit (relais média WebRTC) — le service ne transporte jamais la voix |

## État

- [x] Socle : vérification des jetons Spring, politiques d'accès, en-têtes de
      protection, erreurs standard, sonde de santé, image Docker, tests.
- [x] Appels : contrat ([docs/contrat-appels.md](docs/contrat-appels.md)),
      règles métier (`Calls/Domain`), base PostgreSQL et migration initiale.
- [x] Appels : endpoints, temps réel (SignalR), jetons LiveKit, minuteur de sonnerie.
- [x] Messages : contrat ([docs/contrat-messages.md](docs/contrat-messages.md)),
      conversations de séjour et de support, lu / non lu, temps réel.
- [ ] Push des messages : en attente de la décision « qui envoie les push »
      (aujourd'hui, l'événement est seulement journalisé).

## Lancer en local

Le service refuse de démarrer sans secret JWT, base, service Réservation
ou LiveKit configurés : c'est voulu.

```powershell
# Base locale (PostgreSQL 17 dans Docker, port 5433).
docker compose up -d

# Créer ou mettre à jour les tables.
dotnet tool restore
dotnet ef database update --project src/Atoo.Communication.Api --connection "Host=localhost;Port=5433;Database=atoo_communication;Username=atoo_communication;Password=local-uniquement"

# Une seule fois : le même secret que JWT_SECRET du backend Spring local,
# puis l'adresse, la clé et le secret d'un projet LiveKit Cloud de développement
# (Settings → API Keys). `livekit-server --dev` ne convient pas : son secret
# « secret » est trop court, le service refuse de démarrer (32 caractères minimum).
dotnet user-secrets set "Atoo:Jwt:Secret" "<secret-spring-local>" --project src/Atoo.Communication.Api
dotnet user-secrets set "LiveKit:Url" "wss://<projet>.livekit.cloud" --project src/Atoo.Communication.Api
dotnet user-secrets set "LiveKit:ApiKey" "<cle>" --project src/Atoo.Communication.Api
dotnet user-secrets set "LiveKit:ApiSecret" "<secret-32-caracteres-minimum>" --project src/Atoo.Communication.Api

dotnet run --project src/Atoo.Communication.Api
# → http://localhost:5080/health/live
```

## Tester en local sans Spring

En attendant les services Auth et Réservation, `tools/Atoo.Communication.DevTools`
joue leur rôle sur le poste du développeur : un faux service Réservation et
des jetons au format de Spring. **Outil de développement uniquement** : il
n'est ni référencé par le service ni copié dans l'image Docker (des tests le
vérifient).

```powershell
# Une seule fois : un secret JWT provisoire, tiré au hasard, jamais affiché.
# Ne remplace pas un secret déjà présent. Quand l'équipe Auth donne le vrai
# secret de développement, le remplacer avec « dotnet user-secrets set ».
dotnet run --project tools/Atoo.Communication.DevTools -- secret

# Terminal 1 : le faux service Réservation (127.0.0.1:8089 seulement).
dotnet run --project tools/Atoo.Communication.DevTools -- reservation

# Terminal 2 : le service, branché sur ce faux service Réservation.
dotnet run --project src/Atoo.Communication.Api --launch-profile sans-spring

# Terminal 3 : le scénario complet, étape par étape (rejouable).
dotnet run --project tools/Atoo.Communication.DevTools -- demo
```

La démo configure l'accueil de l'hôtel, fait appeler un voyageur, décrocher
la réception, échanger des messages, vérifie chaque événement temps réel,
puis contrôle qu'un intrus ne voit rien.

Pour essayer soi-même (Postman, Bruno, appli en cours de développement) :
`dotnet run --project tools/Atoo.Communication.DevTools -- jeton <rôle>`
affiche un jeton valable 8 h.

| Rôle | Qui | Peut |
| --- | --- | --- |
| `voyageur` | Awa Traoré | réservations `DEMO-SEJOUR` (en cours), `DEMO-FUTUR` (dans 10 jours), `DEMO-ANNULEE` |
| `voyageur2` | Jean Kouadio | réservation `DEMO-AUTRE` |
| `receptionniste` | Koffi | décrocher, répondre aux messages |
| `gerant` | Mme Bamba (propriétaire) | configurer lignes et postes |
| `menage` | service d'étage | décrocher, **pas** les messages |
| `agent` | support ATOO | conversations de support |

Les jetons sont signés avec le secret local : ils ne valent rien ailleurs.

## Exploitation

| Sonde | Répond 200 quand… | Usage |
| --- | --- | --- |
| `GET /health/live` | le processus répond (aucune dépendance vérifiée) | redémarrer le conteneur s'il ne répond plus |
| `GET /health/ready` | la base PostgreSQL répond (503 sinon) | n'envoyer du trafic qu'à un service prêt |

Le service Réservation et LiveKit ne font pas partie de « prêt » : s'ils
tombent, le service reste utile (lire, répondre, raccrocher) et le dit par
un code clair. Le retirer du trafic aggraverait leur panne.

**Limite générale** : 120 requêtes par minute et par compte (rafale de 60),
30 par minute et par adresse pour les requêtes sans jeton valide. Au-delà :
429 `TOO_MANY_REQUESTS` avec `Retry-After`. Les sondes ne sont jamais limitées.
Derrière le reverse proxy, toutes les requêtes sans jeton semblent venir de
lui : elles partagent ce quota, ce qui ne gêne personne (elles sont refusées).

**Métriques** (OpenTelemetry), publiées seulement si `OTEL_EXPORTER_OTLP_ENDPOINT`
est défini, vers n'importe quel outil qui lit OTLP (Grafana, SigNoz…) :

| Métrique | Sens |
| --- | --- |
| `atoo.calls.started` / `answered` / `missed` | appels lancés, décrochés, manqués |
| `atoo.messages.sent` (`kind`, `side`) | messages, par type de conversation et côté auteur |
| `atoo.reservation_service.failures` | pannes du service Réservation |
| `http.server.*`, `signalr.*`, `aspnetcore.rate_limiting.*`, `http.client.*` | fournies par ASP.NET Core et .NET |

Aucune métrique ne porte d'identifiant (personne, hôtel, réservation) : elles
montrent des tendances, elles ne suivent personne.

## Base de données

- Une base à ce service seul, sans clé étrangère vers une autre base : les
  hôtels, employés et réservations y sont désignés par leurs identifiants publics.
- Les règles critiques sont **garanties par la base**, pas seulement par le code :
  un seul appel vivant par réservation, une seule ligne d'entrée par hôtel,
  un seul service ouvert par employé, un seul décroché gagnant (colonne `xmin`),
  une seule conversation par séjour, un message renvoyé n'est enregistré qu'une fois.
- Nouvelle migration après une modification d'entité :
  `dotnet ef migrations add <Nom> --project src/Atoo.Communication.Api --output-dir Persistence/Migrations`,
  puis **relire le SQL** avec `dotnet ef migrations script`. Un test échoue si
  le modèle et les migrations ne correspondent plus.

Pour vérifier qu'un jeton est accepté : `GET /api/v1/communication/session`
avec `Authorization: Bearer <jeton>`. La réponse dit pour qui le service vous prend.

## Tests

```powershell
dotnet test
```

Docker doit tourner : les tests de base démarrent un PostgreSQL 17 jetable
(Testcontainers), puis le détruisent.

Les tests démarrent le vrai service en mémoire. Ils construisent les jetons
à la main, comme Spring les écrit, pour prouver la compatibilité entre les
deux langages et pas seulement avec la bibliothèque .NET.

Chaque protection a été retirée une à une pour vérifier qu'au moins un test
échoue sans elle (test par mutation). Un test qui passerait de toute façon
ne protège rien.

## Configuration

| Clé (variable d'environnement) | Rôle |
| --- | --- |
| `Atoo__Jwt__Secret` | **Obligatoire.** Secret HS256 partagé avec Spring, 32 octets minimum. Jamais dans un fichier versionné. |
| `Atoo__Jwt__Issuer` | Émetteur attendu. Défaut : `atoo-backend`. |
| `Atoo__Jwt__BackofficeMfaRequired` | Exiger le second facteur des agents ATOO, aligné sur Spring. |
| `Atoo__Cors__AllowedOrigins__0`, `__1`… | Origines web autorisées (Atoo Business, back-office). Vide = aucune. |
| `ConnectionStrings__Communication` | **Obligatoire.** Base PostgreSQL de ce service. |
| `ReservationService__BaseUrl` | **Obligatoire.** Adresse du service Réservation (`https://…`). |
| `ReservationService__StayPath` | Chemin du séjour, avec `{reference}`. Défaut : `/api/v1/booking/reservations/{reference}`. |
| `ReservationService__ActiveStatuses__0`… | États de réservation qui ouvrent les appels. Défaut : `CONFIRMED`. |
| `ReservationService__CancelledStatuses__0`… | États qui ferment la conversation d'un séjour (lisible, plus d'envoi). Défaut : `REJECTED`, `CANCELLED`, `EXPIRED`. |
| `ReservationService__TimeoutSeconds` | Délai d'attente du service Réservation (1 à 30 s). Défaut : 5. |
| `LiveKit__Url` | **Obligatoire.** Serveur LiveKit donné aux applications (`wss://…`). |
| `LiveKit__ApiKey`, `LiveKit__ApiSecret` | **Obligatoires.** Clé et secret de l'API LiveKit (secret : 32 caractères minimum). Jamais dans un fichier versionné. |
| `LiveKit__TokenLifetimeMinutes` | Durée pour entrer dans un appel (1 à 60). Défaut : 5. |
| `Atoo__RateLimit__PermitsPerMinute`, `__Burst` | Limite générale par compte. Défaut : 120 par minute, rafale de 60. |
| `Atoo__RateLimit__AnonymousPermitsPerMinute` | Requêtes sans jeton valide, par adresse. Défaut : 30. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Collecteur de métriques (OTLP). Absent : aucune métrique n'est envoyée. |

## Sécurité : ce qui est vérifié sur chaque jeton

Ces règles reproduisent celles de `JwtService.parseAny` côté Spring.

- Signature HS256 uniquement : `alg: none` et tout autre algorithme sont refusés.
- Émetteur `atoo-backend` et date d'expiration obligatoire, avec 30 s de tolérance d'horloge.
- `tokenType = ACCESS` : un jeton de rafraîchissement (30 jours) n'ouvre jamais l'API.
- `principalType` parmi `CLIENT`, `EMPLOYEE`, `BACKOFFICE`. Ces trois périmètres sont étanches.
- Un jeton passé dans l'URL est ignoré, sauf sur le canal temps réel `/hubs/communication`
  (les navigateurs ne peuvent pas poser d'en-tête sur un WebSocket).
- Un refus n'explique jamais pourquoi le jeton est invalide.
- Fermé par défaut : tout endpoint exige un jeton, sauf les sondes `/health/live` et `/health/ready`.

## Évolutions de sécurité recommandées (côté Spring)

1. **Signature asymétrique (RS256/ES256 + JWKS).** Aujourd'hui, chaque service
   qui vérifie les jetons détient le secret, et peut donc aussi en *fabriquer*.
   Avec une paire de clés, seul Spring signe, et les autres services ne
   reçoivent que la clé publique. Ce service passera à une clé publique dès
   que Spring en publiera une. Le changement se limite à `AtooAuthentication.cs`.
2. **Audience (`aud`).** Un jeton destiné à un service ne devrait pas en
   ouvrir un autre. À exiger ici dès que Spring l'écrira.
