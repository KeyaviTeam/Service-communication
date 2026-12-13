# Atoo — service Communication

Appels et messages dans l'application, entre voyageurs, hôtels et équipe ATOO.
Il remplace WhatsApp et le téléphone classique dans l'écran « Mon séjour ».

| | |
| --- | --- |
| Langage | C# / .NET 10 (LTS, supporté jusqu'en novembre 2028) |
| Appelé par | Atoo Client (mobile), Atoo Business (web), back-office |
| Identité | jetons Keycloak (realms `business` et `client`) ; droits du personnel par message RabbitMQ |
| Voix | LiveKit (relais média WebRTC) — le service ne transporte jamais la voix |

## État

- [x] Socle : jetons Keycloak, droits du personnel par hôtel, en-têtes de
      protection, erreurs au format commun, sondes de santé, image Docker, tests.
- [x] Appels : contrat ([docs/contrat-appels.md](docs/contrat-appels.md)),
      règles métier (`Calls/Domain`), endpoints, temps réel (SignalR), jetons
      LiveKit, minuteur de sonnerie.
- [x] Messages : contrat ([docs/contrat-messages.md](docs/contrat-messages.md)),
      conversations de séjour et de support, lu / non lu, temps réel.
- [x] Séjours par messages (`communication.reservation-events`) : copie locale
      des réservations confirmées, plus aucun appel au service Réservation.
- [ ] Push des messages : en attente de la décision « qui envoie les push »
      (aujourd'hui, l'événement est seulement journalisé).

## Lancer en local

Le service tourne sur l'infra commune locale : dépôt **atoo-infra**, branche
`dev`, cloné à côté de ce dépôt, avec son `.env` copié de `.env.example`. Sa
base est `communication`, sur le PostgreSQL commun (port 5433). Les mots de
passe de test sont lus dans ce `.env`, jamais recopiés dans ce dépôt.

Le service refuse de démarrer sans base, Keycloak, RabbitMQ ou LiveKit
configurés : c'est voulu.

```powershell
# Dans atoo-infra : l'infra commune (PostgreSQL, RabbitMQ, Keycloak).
docker compose up -d

# Ici : les secrets locaux (base, RabbitMQ), puis les tables.
dotnet tool restore
dotnet run --project tools/Atoo.Communication.DevTools -- secrets
dotnet run --project tools/Atoo.Communication.DevTools -- migrer

# Une seule fois : l'adresse, la clé et le secret d'un projet LiveKit Cloud de
# développement (Settings → API Keys). `livekit-server --dev` ne convient pas :
# son secret « secret » est trop court, le service refuse de démarrer
# (32 caractères minimum).
dotnet user-secrets set "LiveKit:Url" "wss://<projet>.livekit.cloud" --project src/Atoo.Communication.Api
dotnet user-secrets set "LiveKit:ApiKey" "<cle>" --project src/Atoo.Communication.Api
dotnet user-secrets set "LiveKit:ApiSecret" "<secret-32-caracteres-minimum>" --project src/Atoo.Communication.Api

dotnet run --project src/Atoo.Communication.Api
# → http://localhost:5080/health/live
```

Deux comptes PostgreSQL, comme pour tous les services :

- `communication_flyway` crée et modifie les tables (migrations seulement) ;
- `communication_app` lit et écrit, sans pouvoir changer le schéma (le service).

Relancez `secrets` si atoo-infra change ses mots de passe de test.

## Outils de développement

`tools/Atoo.Communication.DevTools` travaille avec l'infra commune locale.
**Outil de développement uniquement** : il n'est ni référencé par le service
ni copié dans l'image Docker (des tests le vérifient).

```powershell
# Un vrai jeton du Keycloak local (15 minutes), pour Postman, Bruno ou une appli.
dotnet run --project tools/Atoo.Communication.DevTools -- jeton receptionniste

# Donner (ou retirer avec -r) ses droits à un employé de test dans l'hôtel de
# démonstration, comme le ferait le message staff.access.updated.
dotnet run --project tools/Atoo.Communication.DevTools -- droits receptionniste

# Le voyageur de test (client.test) a une réservation confirmée : vrai message
# reservation.confirmed sur RabbitMQ, comme l'enverra Hébergement. Arrivée
# aujourd'hui, ou dans N jours. La commande affiche la référence.
dotnet run --project tools/Atoo.Communication.DevTools -- reservation

# Puis, avec cette référence : il arrive (chambre facultative), repart, ou annule.
dotnet run --project tools/Atoo.Communication.DevTools -- arrivee DEMO-20261204-170843 305
dotnet run --project tools/Atoo.Communication.DevTools -- depart DEMO-20261204-170843
dotnet run --project tools/Atoo.Communication.DevTools -- annuler DEMO-20261204-170843

# Tout le parcours contre le service lancé : réservation, accueil téléphonique,
# appel décroché, messages, temps réel, cloisonnement, départ, annulation.
# Chaque étape affiche ok ou s'arrête net.
dotnet run --project tools/Atoo.Communication.DevTools -- demo
```

`reservation`, `arrivee`, `depart`, `annuler` et `demo` publient avec le
compte admin RabbitMQ de test d'atoo-infra (le compte `communication` ne
peut que lire ses files).

| Rôle | Compte Keycloak | Ici |
| --- | --- | --- |
| `voyageur` | `client.test` (realm `client`) | ses appels et ses conversations |
| `receptionniste` | `reception.test` | décrocher (`calls.answer`), répondre (`messages.reply`), après `droits` |
| `gerant` | `gerant.test` | tout, comme propriétaire (lignes et postes compris), après `droits` |
| `agent` | `admin.test` (application `atoo-backoffice`) | conversations de support seulement |
| `communication` | compte de service `communication-service` | **rien** : refusé dès le jeton |

L'hôtel de démonstration a le même identifiant que dans les outils de Séjour
et de la Facturation : `6f1d2c3b-4a5e-4f60-8a7b-9c0d1e2f3a4b`. L'employé
l'envoie dans l'en-tête `X-Establishment-Id`.

## Exploitation

| Sonde | Répond 200 quand… | Usage |
| --- | --- | --- |
| `GET /health/live` | le processus répond (aucune dépendance vérifiée) | redémarrer le conteneur s'il ne répond plus |
| `GET /health/ready` | la base PostgreSQL répond (503 sinon) | n'envoyer du trafic qu'à un service prêt |

RabbitMQ et LiveKit ne font pas partie de « prêt » :
s'ils tombent, le service reste utile (lire, répondre, raccrocher) et le dit
par un code clair. Le retirer du trafic aggraverait leur panne.

**Limite générale** : 120 requêtes par minute et par compte (rafale de 60),
30 par minute et par adresse pour les requêtes sans jeton valide. Au-delà :
429 `API_RATE_LIMIT_EXCEEDED` avec `Retry-After`. Les sondes ne sont jamais
limitées. Derrière le reverse proxy, toutes les requêtes sans jeton semblent
venir de lui : elles partagent ce quota, ce qui ne gêne personne (elles sont
refusées).

**Erreurs** : même format JSON que les autres services (`timestamp`,
`status`, `code`, `message`, `path`, `traceId`, `reason`,
`remainingAttempts`, `errors`). Les applications lisent `code` ; `message`
s'affiche tel quel. Chaque réponse porte `X-Trace-Id`, repris de l'appelant
s'il est valide : c'est le fil à suivre dans les journaux.

**Messages** : files `communication.catalogue-events` (droits des employés,
`staff.access.updated`) et `communication.reservation-events` (réservations :
`reservation.confirmed`, `cancelled`, `rejected`, `expired`, `stay.checked_in`,
`stay.checked_out`, `stay.departure_passed`, `stay.extended`), créées par atoo-infra. Un message incohérent part
aussitôt en file d'erreur (`….dlq`), intact ; une panne passagère (base
indisponible) le remet en file avec un délai croissant.

**Métriques** (OpenTelemetry), publiées seulement si `OTEL_EXPORTER_OTLP_ENDPOINT`
est défini, vers n'importe quel outil qui lit OTLP (Grafana, SigNoz…) :

| Métrique | Sens |
| --- | --- |
| `atoo.calls.started` / `answered` / `missed` | appels lancés, décrochés, manqués |
| `atoo.messages.sent` (`kind`, `side`) | messages, par type de conversation et côté auteur |
| `atoo.communication.events` (`type`, `outcome`) | messages RabbitMQ reçus, par issue |
| `atoo.communication.tokens.rejected` | jetons refusés |
| `http.server.*`, `signalr.*`, `aspnetcore.rate_limiting.*`, `http.client.*` | fournies par ASP.NET Core et .NET |

Aucune métrique ne porte d'identifiant (personne, hôtel, réservation) : elles
montrent des tendances, elles ne suivent personne.

## Base de données

- Une base à ce service seul, sans clé étrangère vers une autre base : les
  hôtels, employés et réservations y sont désignés par leurs identifiants publics.
- Outre le métier (appels, lignes, postes, conversations, messages) :
  `staff_access`, copie des droits des employés tenue à jour par
  `staff.access.updated` (un ancien message arrivé en retard ne rend jamais
  des droits retirés) ; `stays`, copie des réservations (hôtel, compte du
  voyageur, nom du contact, dates, chambres, confirmée / arrivée / partie /
  fermée), sans e-mail, téléphone ni montant ; et `processed_messages`, les
  messages déjà traités (un message reçu deux fois n'agit qu'une fois).
- Séjours : le voyageur ne voit un séjour qu'une fois la réservation
  confirmée (ou l'arrivée connue). Le départ et la fermeture (annulation,
  refus, expiration) sont définitifs : un message plus ancien livré en retard
  ne les défait pas. Une réservation ne change jamais d'hôtel ni de
  référence par message (file d'erreur).
- Les règles critiques sont **garanties par la base**, pas seulement par le code :
  un seul appel vivant par réservation, une seule ligne d'entrée par hôtel,
  un seul service ouvert par employé, un seul décroché gagnant (colonne `xmin`),
  une seule conversation par séjour, un message renvoyé n'est enregistré qu'une fois.
- Nouvelle migration après une modification d'entité :
  `dotnet ef migrations add <Nom> --project src/Atoo.Communication.Api --output-dir Persistence/Migrations`,
  puis **relire le SQL** avec `dotnet ef migrations script`. Un test échoue si
  le modèle et les migrations ne correspondent plus.

Pour vérifier qu'un jeton est accepté : `GET /api/v1/communication/session`
avec `Authorization: Bearer <jeton>`. La réponse dit pour qui le service vous
prend (`GUEST`, `STAFF` ou `AGENT`).

## Tests

```powershell
dotnet test
```

Docker doit tourner : les tests de bout en bout démarrent un vrai PostgreSQL
17 et un vrai RabbitMQ (Testcontainers), puis les détruisent. Ils couvrent les
règles métier, le cloisonnement (voyageur, employé, autre hôtel, agent),
chaque permission sur chaque route, les droits reçus par message (doublons,
ordre, messages invalides en file d'erreur), le temps réel (SignalR) et les
jetons piégés (signature, algorithme, émetteur, application, rôle,
expiration, comptes de service).

Méthode : retirer une protection doit faire échouer au moins un test (test
par mutation). Un test qui passerait de toute façon ne protège rien.

## Configuration

| Clé (variable d'environnement) | Rôle |
| --- | --- |
| `ConnectionStrings__Communication` | **Obligatoire.** Base PostgreSQL de ce service (compte `communication_app`). |
| `Atoo__Keycloak__BusinessIssuer` | **Obligatoire.** Realm du personnel et des agents (`…/realms/business`). |
| `Atoo__Keycloak__ClientIssuer` | **Obligatoire.** Realm des voyageurs (`…/realms/client`). |
| `Atoo__Keycloak__RequireHttpsMetadata` | `true` hors du poste de développement. |
| `Atoo__Keycloak__StaffApplications__0`, `__GuestApplications__0`, `__AgentApplications__0` | Applications acceptées. Défaut : `atoo-business`, `atoo-mobile`, `atoo-backoffice`. |
| `RabbitMq__Host`, `__Port`, `__VirtualHost`, `__UserName` | Courtier de messages (compte `communication`). |
| `RabbitMq__Password` | **Obligatoire.** Mot de passe RabbitMQ. Jamais dans un fichier versionné. |
| `RabbitMq__Enabled` | `false` coupe l'écoute des messages (tests seulement). |
| `Atoo__Cors__AllowedOrigins__0`, `__1`… | Origines web autorisées (Atoo Business, back-office). Vide = aucune. |
| `Stays__DefaultTimeZone` | Fuseau IANA des hôtels, pour juger « aujourd'hui » chez eux. Défaut : `Africa/Abidjan`. |
| `LiveKit__Url` | **Obligatoire.** Serveur LiveKit donné aux applications (`wss://…`). |
| `LiveKit__ApiKey`, `LiveKit__ApiSecret` | **Obligatoires.** Clé et secret de l'API LiveKit (secret : 32 caractères minimum). Jamais dans un fichier versionné. |
| `LiveKit__TokenLifetimeMinutes` | Durée pour entrer dans un appel (1 à 60). Défaut : 5. |
| `Atoo__RateLimit__PermitsPerMinute`, `__Burst` | Limite générale par compte. Défaut : 120 par minute, rafale de 60. |
| `Atoo__RateLimit__AnonymousPermitsPerMinute` | Requêtes sans jeton valide, par adresse. Défaut : 30. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Collecteur de métriques (OTLP). Absent : aucune métrique n'est envoyée. |

Une configuration incomplète empêche le démarrage (message clair, jamais la
valeur d'un secret).

## Sécurité : ce qui est vérifié sur chaque jeton

Comme Séjour et la Facturation : jetons Keycloak RS256 seulement, signés par
l'un des deux realms (`business`, `client`), émetteur et expiration vérifiés
(30 s de tolérance), jeton d'accès (`typ = Bearer`), application connue
(`azp`) et rôle attendu. Trois périmètres étanches :

| Qui | Jeton | Accès |
| --- | --- | --- |
| Voyageur | realm `client`, `atoo-mobile`, rôle `client` | ses appels et ses conversations |
| Employé | realm `business`, `atoo-business`, rôle `hotel-staff` | l'hôtel désigné, selon ses permissions |
| Agent ATOO | realm `business`, `atoo-backoffice`, rôle `atoo-admin` | les conversations de support, rien d'autre |

Les comptes de service, un `atoo-admin` venu d'une autre application et un
jeton du back-office sans `atoo-admin` sont refusés (401). Le second facteur
des agents doit être exigé par Keycloak (demandé à atoo-infra, voir
[docs/notes-equipes/auth.md](docs/notes-equipes/auth.md)), pas par ce service.

Un employé dit pour quel hôtel il agit (`X-Establishment-Id`) ; le service
vérifie dans sa copie `staff_access` qu'il y travaille et qu'il a la
permission de la route : `calls.answer` (décrocher, prendre son service),
`calls.manage` (lignes et postes) ou `messages.reply` (conversations). Le
propriétaire les a toutes. Sinon : 403 `ESTABLISHMENT_REQUIRED`,
`ESTABLISHMENT_ACCESS_DENIED` ou `INSUFFICIENT_PERMISSION`. Un droit retiré
ferme la porte tout de suite, même avec un jeton encore valide.

Fermé par défaut : toute route exige un jeton, sauf les sondes. Sur
`/hubs/communication` seulement (WebSocket), le jeton et l'hôtel peuvent
passer dans l'URL (`access_token`, `establishmentId`) ; les journaux du
reverse proxy ne doivent pas enregistrer ces paramètres. Un employé n'y entre
qu'avec `calls.answer` ou `messages.reply` sur l'hôtel désigné, et la
connexion est fermée quand le jeton expire. Un refus n'explique jamais
pourquoi le jeton est invalide.

## Déploiement (VPS, environnement dev)

Sur la branche `dev`, le `Jenkinsfile` lance les tests, publie l'image
`ghcr.io/keyaviteam/atoo-communication` (tags `dev` et `dev-<commit>`) puis
relance le service dans la plateforme d'atoo-infra
(`/docker/atoo/dev/platform`, service `communication`, profil `dotnet`).

- **Migrations** : l'image contient un bundle EF (`/app/efbundle`). Le
  conteneur `communication-migrations` le lance à chaque déploiement avec le compte
  `communication_flyway` ; le service ne démarre qu'après leur réussite et tourne
  avec `communication_app`. En local, `DevTools migrer` reste le moyen habituel.
- **Configuration** : les variables du service sont posées dans
  `atoo-infra/deploy/dev/compose.yaml` (secrets dans le `.env` du VPS).
- Mode d'emploi complet : `atoo-infra/docs/deploiement-dev.md`.
