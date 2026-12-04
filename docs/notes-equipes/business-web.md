# Note à l'équipe Atoo Business (web)

**En bref :** la réception reçoit les appels des voyageurs et leurs messages
**dans Business**. Les postes qui sonnent sont choisis par l'hôtel ; on ne
fait jamais sonner un téléphone personnel par défaut. L'appli peut commencer
**tout de suite** avec les outils de développement : vrais jetons du
Keycloak local (`gerant`, `receptionniste`) et droits de test (README du
service). Chaque requête de l'hôtel porte l'en-tête `X-Establishment-Id`
(l'hôtel choisi), et le canal temps réel `?establishmentId=`.

## À faire

### 1. Réglages (gérant, permission `calls.manage`)

- **Lignes** : « Réception » (ligne d'entrée des voyageurs), éventuellement
  d'autres, une ligne de secours, le délai de sonnerie (10 à 60 s).
- **Membres** de chaque ligne.
- **Postes autorisés** : enregistrer la tablette ou l'ordinateur d'accueil.
  Le serveur rend un **secret affiché une seule fois** : le garder sur ce
  poste seulement, jamais dans un cookie ni dans un fichier partagé. Poste
  perdu ou volé → **révoquer** (coupe aussitôt le service ouvert dessus).

### 2. « Je prends les appels » (permission `calls.answer`)

- `POST /hotel/duty` avec les en-têtes `X-Atoo-Device-Id` et
  `X-Atoo-Device-Secret` du poste.
- **Signe de vie toutes les 30 s** (`POST /hotel/duty/heartbeat`). Sans
  signe de vie pendant 90 s, le service se termine (12 h maximum).
  Attention : un onglet en arrière-plan ralentit ses minuteries (jusqu'à une
  fois par minute dans Chrome) ; garder l'onglet de réception visible, ou
  prévenir l'employé quand la reprise de service est nécessaire
  (`DUTY_NOT_ACTIVE`).
- Ce clic sert aussi d'**interaction utilisateur** : sans elle, le
  navigateur bloque le son de la sonnerie.

### 3. Recevoir un appel

- Canal temps réel `@microsoft/signalr` sur
  `/hubs/communication?establishmentId=<hôtel>`, jeton dans
  `accessTokenFactory`. Changer d'hôtel = rouvrir la connexion. À chaque (re)connexion, relire l'état par l'API.
- `CallRinging` → sonner et afficher le nom du voyageur, sa chambre, sa
  réservation. `CallStopRinging` → arrêter (décroché ailleurs, annulé, manqué).
- Décrocher : `POST /hotel/calls/{id}/answer` → `media: { url, token, room }`,
  puis rejoindre la salle avec le SDK web **`livekit-client`** (micro
  seulement). Refuser : `…/decline` (ne fait taire que ce poste).
- `CallMissed` → liste « à rappeler » : `…/callback/claim` (« je rappelle »),
  puis `…/callback/done`.

### 4. Messages (permission `messages.reply`)

- Boîte de réception : `GET /hotel/conversations?filter=to-handle` (le
  dernier mot est au voyageur), puis toutes.
- Répondre avec un `clientMessageId` (UUID gardé pour les nouvelles
  tentatives), marquer lu, `MessageReceived` en temps réel pour tous les
  employés connectés qui ont la permission.
- Écrire au support ATOO : `GET /hotel/support/conversation`.
- Afficher le texte **comme du texte**, jamais comme du HTML.

### 5. Côté configuration

Donnez-nous l'**adresse exacte** de Business (préproduction, production) :
elle doit être autorisée ici (`Atoo__Cors__AllowedOrigins`), sinon le
navigateur bloque les requêtes. En local, `http://localhost:5173` l'est déjà.

## Erreurs

Format commun des services Atoo : un `code` stable et un `message` prêt à
montrer ; `403 ESTABLISHMENT_ACCESS_DENIED` ou `INSUFFICIENT_PERMISSION` si
l'employé n'a pas accès. Citer `X-Trace-Id` au support. Sur un **429**, respecter l'en-tête `Retry-After`.
