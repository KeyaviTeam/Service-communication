# Note à l'équipe Atoo Client (mobile)

**En bref :** WhatsApp disparaît. Le voyageur appelle son hôtel et lui écrit
**dans l'application**, et écrit au support ATOO de la même façon. Le service
est prêt. Jetons : ceux du realm Keycloak `client` (application
`atoo-mobile`). La conversation et les appels s'ouvrent à la
confirmation de la réservation (pas avant). En local : `reservation`
puis `demo` dans les outils du service (README, « Outils de développement »).

## À faire

### 1. Remplacer WhatsApp

Fichiers concernés aujourd'hui : `features/support/contact.ts`,
`screens/Profile/HelpCenter.tsx`, `screens/Dash_Sejour/HomeSejour.tsx`.

- Tuile **« Message »** de Mon séjour (catégorie `MESSAGE` des services de
  séjour) → ouvre la conversation du séjour :
  `GET /client/stays/{reference}/conversation`. La catégorie `MESSAGE`
  disparaît des demandes de service.
- Centre d'aide → conversation support : `GET /client/support/conversation`.
- Bouton **« Appeler l'hôtel »** dans Mon séjour.

### 2. Un seul canal temps réel

- Bibliothèque `@microsoft/signalr`, adresse `/hubs/communication`, jeton
  passé par `accessTokenFactory` (le même jeton d'accès que pour l'API).
- Reconnexion automatique ; **à chaque (re)connexion, relire l'état par
  l'API** (un événement manqué ne casse rien, le serveur fait foi).
- Événements reçus par le voyageur : `CallAnswered`, `CallEnded`,
  `MessageReceived`, `ConversationRead`.

### 3. Appeler

1. `GET /client/stays/{reference}/call-availability` → si `available` est
   faux, afficher la raison et **proposer un message** (`NO_ONE_ON_DUTY`,
   `OUTSIDE_CONTACT_WINDOW`…).
2. `POST /client/stays/{reference}/calls` → `media: { url, token, room }`.
3. Rejoindre la salle LiveKit avec `url` et `token` (**micro seulement** ;
   le jeton sert 5 minutes pour entrer).
4. Raccrocher : `POST /client/calls/{callId}/hangup`, et quitter la salle à
   l'événement `CallEnded`.

**LiveKit en React Native** : SDK `@livekit/react-native` (+ son module
WebRTC et son plugin Expo). Il demande un **build de développement**
(`expo-dev-client`, déjà installé) : il ne marche pas dans Expo Go.
Permission micro à déclarer (iOS et Android), avec un texte clair en français.

### 4. Écrire

- Envoi : `POST /client/conversations/{id}/messages` avec
  `{ clientMessageId, text }`. **`clientMessageId` est un UUID choisi par
  l'appli et gardé pour les nouvelles tentatives** : sur un réseau qui coupe,
  renvoyer le même message avec le même identifiant ; il n'est enregistré
  qu'une fois (201 la première fois, 200 ensuite).
- Lecture : 50 messages par page, du plus récent au plus ancien
  (`?before={id du plus ancien affiché}` pour la page suivante).
- « Vu » : `POST …/read` avec le dernier message affiché.
- Afficher le texte **comme du texte**, jamais comme du HTML.
- Une conversation fermée (`CONVERSATION_CLOSED`, 7 jours après le départ ou
  réservation annulée) reste lisible : masquer la zone de saisie et proposer
  le support ATOO.

### 5. Erreurs

Format commun des services Atoo : un `code` stable et un `message` déjà
rédigé pour être montré ; citer `X-Trace-Id` au support. Sur un **429**, lire l'en-tête `Retry-After` (secondes)
avant de réessayer.

## Pas encore disponible

- **Push des messages** application fermée : en attente de la décision
  « qui envoie les push ». En attendant, le temps réel suffit appli ouverte.
- Photos et documents dans les messages : plus tard.
