# Contrat — Appels dans l'application

> Document de référence pour les équipes Client (mobile), Business (web),
> Hébergement (droits du personnel, réservations). Il décrit ce que le service Communication
> expose et ce qu'il attend des autres services.
>
> Statut : **implémenté** (routage par lignes validé). Toute évolution
> incompatible passera par une nouvelle version (`/api/v2/…`).

---

## 1. Principe

- Le voyageur n'appelle pas une personne : il appelle une **ligne** de son
  hôtel (« Réception » par défaut).
- Seuls sonnent les employés **affectés à la ligne**, **de service** et
  **connectés sur un poste autorisé** par l'hôtel. Jamais tout le personnel,
  jamais un téléphone personnel par défaut.
- Sans réponse, l'appel **bascule vers la ligne de secours**, puis devient
  un **appel manqué à rappeler**.
- La voix passe par LiveKit (WebRTC, chiffrée). Ce service décide **qui**
  entre dans un appel ; il ne transporte et n'enregistre jamais la voix.

## 2. Vocabulaire

| Terme | Sens |
| --- | --- |
| **Ligne** | Point d'appel d'un hôtel (Réception, Room service…). Une seule ligne par hôtel est la ligne d'entrée des voyageurs. |
| **Membre** | Employé affecté à une ligne. |
| **Poste autorisé** | Appareil enregistré par un responsable de l'hôtel (tablette d'accueil, téléphone de service). Il reçoit un secret affiché une seule fois. |
| **Service** (« Je prends les appels ») | Période pendant laquelle un employé peut sonner, depuis un poste autorisé. Fin manuelle, ou automatique : 12 h maximum, ou 90 s sans signe de vie du poste. |
| **Ligne de secours** | Ligne qui sonne en plus si personne ne décroche à temps sur la ligne appelée. Un seul niveau de bascule. |

## 3. Cycle de vie d'un appel

```text
                 décroché                      raccroché
  RINGING ───────────────────▶ ANSWERED ───────────────────▶ ENDED
     │                                    (ou 30 min maximum)
     ├── le voyageur raccroche avant ──▶ CANCELLED
     │
     └── délai écoulé ─┬─ ligne de secours disponible ─▶ RINGING (étape secours,
                       │                                  la ligne appelée sonne toujours)
                       └─ sinon ─────────────────────▶ MISSED ─▶ rappel pris ─▶ rappel fait
```

Règles :

- **Le premier qui décroche prend l'appel.** Deux décrochés simultanés : un
  seul gagne, l'autre reçoit `CALL_ALREADY_ANSWERED`.
- **Refuser ne fait taire que son propre poste.** Si tous les postes de
  l'étape ont refusé, la bascule a lieu tout de suite, sans attendre le délai.
- **Personne de service sur la ligne appelée** : la ligne de secours sonne
  tout de suite, sans attendre le délai.
- Délai de sonnerie par ligne : 25 s par défaut, réglable de 10 à 60 s.
- Un seul appel en cours (`RINGING` ou `ANSWERED`) par réservation.
- 5 tentatives au plus par voyageur sur 10 minutes.
- Un appel manqué peut être **pris en charge** par n'importe quel membre de
  la ligne (« je rappelle »), puis marqué **rappelé**.

## 4. Fenêtre d'appel

Le voyageur peut appeler l'hôtel **de 3 jours avant la date d'arrivée jusqu'à
la fin du jour de départ**, en heure locale de l'hôtel, et seulement si sa
réservation est active (ni annulée, ni refusée, ni expirée).

## 5. Endpoints

Préfixe commun : `/api/v1/communication`. Corps et réponses en JSON ; les
états (`Ringing`, `Answered`, `Missed`…) sont écrits **en toutes lettres**.
Erreurs au format commun des services Atoo (JSON : `code` stable, section 7,
et `message` déjà rédigé pour être montré, plus `status`, `path`, `traceId`…).
Chaque réponse porte l'en-tête `X-Trace-Id`, à citer au support.

Qui appelle est lu **dans le jeton**, jamais dans l'URL ou le corps. Un
appel, une ligne ou un poste d'un autre hôtel (ou d'un autre voyageur)
répond `404`, jamais `403` : on n'apprend pas à un curieux qu'il existe.

### Voyageur (jeton Keycloak du realm `client`, rôle `client`)

| Méthode | Route | Rôle | Réponse |
| --- | --- | --- | --- |
| `GET` | `/client/stays/{reference}/call-availability` | Peut-on appeler maintenant ? Sinon, pourquoi (pour proposer un message). | `{ available, reason }` — `reason` : `NO_ONE_ON_DUTY`, `OUTSIDE_CONTACT_WINDOW`, `NO_GUEST_LINE`, `CALL_IN_PROGRESS`, `TOO_MANY_CALLS` |
| `POST` | `/client/stays/{reference}/calls` | Lancer un appel. | `201 { call, media: { url, token, room } }` |
| `GET` | `/client/stays/{reference}/calls` | Mes 50 derniers appels pour ce séjour. | liste d'appels |
| `GET` | `/client/calls/{callId}` | État d'un de mes appels. | appel |
| `POST` | `/client/calls/{callId}/hangup` | Raccrocher (ou annuler s'il sonne encore). | appel |

`reference` : lettres, chiffres, `-` et `_`, 64 caractères au plus. Sinon
`400 INVALID_REQUEST`, avant toute lecture de la base.

Un appel vu par le voyageur ne contient **aucun identifiant d'employé** :
il parle à « la réception », pas à une personne qu'on pourrait cibler.

### Hôtel (jeton Keycloak du realm `business`, rôle `hotel-staff`)

Chaque requête dit pour quel hôtel elle agit : en-tête
`X-Establishment-Id: <UUID public de l'hôtel>`. Le service vérifie que
l'employé y travaille et qu'il a la permission de la route, d'après les
droits reçus d'Hébergement (`staff.access.updated`). Sinon `403` avec
`ESTABLISHMENT_REQUIRED`, `ESTABLISHMENT_ACCESS_DENIED` ou
`INSUFFICIENT_PERMISSION`.

| Méthode | Route | Rôle | Permission |
| --- | --- | --- | --- |
| `GET` | `/hotel/calls?status=Missed` | 100 derniers appels de l'hôtel, filtrables par état. | `calls.answer` |
| `POST` | `/hotel/calls/{id}/answer` | Décrocher. Réponse : `{ call, media }`. | `calls.answer` |
| `POST` | `/hotel/calls/{id}/decline` | Faire taire son poste. | `calls.answer` |
| `POST` | `/hotel/calls/{id}/hangup` | Raccrocher (seul celui qui a décroché). | `calls.answer` |
| `POST` | `/hotel/calls/{id}/callback/claim` | « Je rappelle » (membres de la ligne appelée). | `calls.answer` |
| `POST` | `/hotel/reservations/{reference}/call` | Appeler le voyageur dans l'appli depuis sa réservation (section 9 bis). Réponse 201 : `{ call, media }`. | `calls.answer` |
| `POST` | `/hotel/calls/{id}/callback/done` | Rappel fait. | `calls.answer` |
| `POST` | `/hotel/duty` | Prendre son service depuis ce poste (en-têtes ci-dessous). | `calls.answer` |
| `GET` | `/hotel/duty` | Mon service en cours (`204` si aucun). | `calls.answer` |
| `POST` | `/hotel/duty/heartbeat` | Signe de vie du poste, **toutes les 30 s**. | `calls.answer` |
| `DELETE` | `/hotel/duty` | Quitter son service. | `calls.answer` |
| `GET` | `/hotel/lines` | Lignes de l'hôtel et leurs membres. | `calls.manage` |
| `POST` | `/hotel/lines` | Créer : `{ name, isGuestEntry, ringTimeoutSeconds, backupLineId }`. | `calls.manage` |
| `PUT` | `/hotel/lines/{id}` | Modifier les mêmes réglages. | `calls.manage` |
| `PUT` | `/hotel/lines/{id}/members` | Remplacer les membres : `{ employeeIds: [...] }` (50 au plus). | `calls.manage` |
| `GET` | `/hotel/devices` | Postes autorisés (jamais leur secret). | `calls.manage` |
| `POST` | `/hotel/devices` | Enregistrer : `{ label }`. Réponse : `{ device, secret }`. | `calls.manage` |
| `DELETE` | `/hotel/devices/{id}` | Révoquer. Coupe aussitôt le service ouvert sur ce poste. | `calls.manage` |
| `GET` | `/hotel/virtual-receptionist` | Réglage du réceptionniste virtuel (désactivé si jamais réglé). | `calls.manage` |
| `PUT` | `/hotel/virtual-receptionist` | Enregistrer : `{ enabled, mode, teamOffFrom, teamOffUntil, notes }`. | `calls.manage` |

Le propriétaire de l'hôtel (`owner: true` dans ses droits) a toutes les
permissions.

**Prise de service.** L'appareil envoie deux en-têtes, reçus une seule fois
à l'enregistrement du poste et rangés dans son stockage sécurisé :

```http
X-Atoo-Device-Id: 0193a5c1-…
X-Atoo-Device-Secret: 43 caractères base64url
```

Poste inconnu, d'un autre hôtel, révoqué ou mauvais secret : une seule et
même réponse, `403 DEVICE_NOT_AUTHORIZED`. Prendre son service sur un autre
poste clôt le précédent : un employé ne sonne que sur un poste à la fois.

**Ligne d'entrée.** Passer une ligne en `isGuestEntry: true` retire ce rôle
à l'ancienne, dans la même opération.

### Réceptionniste virtuel

Option de l'hôtel, payante (gratuite en phase 1). Un seul agent vocal
LiveKit pour tous les hôtels ; ce qui change d'un hôtel à l'autre lui est
donné à chaque appel (voir [receptionniste-virtuel/agent-builder.md](receptionniste-virtuel/agent-builder.md)).

- **Modes** : `WhenNoAnswer` (l'agent prend l'appel quand personne ne
  décroche, après la ligne de secours, ou tout de suite si personne n'est
  de service) ; `InsteadOfTeam` (l'agent répond à la place de l'équipe,
  pendant la plage `teamOffFrom`–`teamOffUntil` à l'heure de l'hôtel,
  `"HH:mm"`, qui peut passer minuit ; sans plage, tout le temps).
- **`notes`** : « Infos pour le réceptionniste » (2 000 caractères au plus) :
  horaires du petit-déjeuner et de la réception, wifi, parking, accès,
  règles. La fiche de l'agent y ajoute la fiche publique d'Hébergement et
  la carte de Services du séjour.
- **Appel pris par l'agent** : l'état reste `Answered` (les applis déjà
  installées l'affichent comme un décroché), avec `virtualReceptionist: true`
  côté voyageur et `answeredByAgent: true` côté hôtel. Durée maximale
  **10 minutes**. Aucun employé ne peut le décrocher ni le raccrocher.
- **Repli** : si LiveKit ne prend pas l'agent, l'appel suit le chemin
  d'avant (l'équipe sonne, ou appel manqué à rappeler). Interrupteur
  général `VirtualReceptionist:Enabled` fermé : comme si l'option n'existait pas.
- **Résumé de fin d'appel** : `POST /api/v1/communication/agent/summary`,
  appelé par LiveKit (sans jeton Keycloak), en-tête `X-Atoo-Agent-Key`
  obligatoire (seule son empreinte SHA-256 est configurée ici). Corps
  limité à 64 Kio. `204` si appliqué (ou déjà appliqué : même `job_id`),
  `401` sans la bonne clé, `404 CALL_NOT_FOUND` si l'appel n'a pas été pris
  par l'agent. Effets : l'appel se termine (`AgentFinished`), un message
  pour la réception le met « à rappeler » (`callbackRequested`), les
  demandes (`HOUSEKEEPING`, `ROOM_SERVICE`, `ASSISTANCE`) sont créées dans
  Services du séjour. `INCIDENT` (panne, dégât) reste dans le résumé :
  Business le fait signaler à la maintenance par la réception. Le résumé lu est visible dans `agentSummary` du
  journal de l'hôtel.
- **Côté voyageur** : une fois le résumé reçu (souvent quelques secondes
  après la fin de l'appel), l'appel porte `transmitted` :
  `{ requests: string[], messages: string[], questions: string[] }`, en
  texte seulement (ni catégorie, ni texte illisible). `null` avant le
  résumé et pour un appel décroché par l'équipe. L'appli relit l'appel
  quelques secondes après la fin pour l'afficher.

### Temps réel (SignalR, `/hubs/communication`)

Connexion avec le même jeton d'accès : en-tête `Authorization`, ou paramètre
`access_token` dans l'URL (navigateurs, WebSocket). Ce paramètre n'est
accepté **que sur `/hubs/communication`**, jamais sur l'API. Un employé
donne aussi son hôtel : `?establishmentId=<UUID>` (pas d'en-tête possible
sur un WebSocket) ; il n'entre qu'avec `calls.answer` ou `messages.reply` sur
cet hôtel. La connexion est fermée quand le jeton expire. Le même canal
porte les messages ([contrat-messages.md](contrat-messages.md)).

Le canal va dans un seul sens : le serveur prévient, les applications
agissent par l'API HTTP. Chacun ne reçoit que ce qui le concerne.

| Événement | Destinataires | Contenu |
| --- | --- | --- |
| `CallRinging` | postes qui doivent sonner | `{ callId, lineName, guestName, roomNumber, reservationReference, ringDeadline }` |
| `CallStopRinging` | postes qui sonnaient | `{ callId, status }` — décroché ailleurs, annulé ou manqué. |
| `CallAnswered` | voyageur | `{ callId, status }` |
| `CallEnded` | voyageur et employé en ligne | `{ callId, status }` |
| `CallMissed` | membres de la ligne appelée | `{ callId, status }` — nouvel appel à rappeler. |

Une notification perdue (application fermée, réseau coupé) ne casse rien :
l'état fait foi côté serveur. À l'ouverture, les applications relisent
l'état par l'API.

### Voix (LiveKit)

`media` contient l'adresse du serveur LiveKit, un jeton valable **5 minutes
pour entrer** (une fois connecté, LiveKit maintient la session) et la salle
(= identifiant de l'appel). Droits : micro et écoute seulement ; ni caméra,
ni partage d'écran, ni canal de données. L'employé apparaît sous le nom
« Réception ».

## 6. Ce que ce service attend des autres

### Authentification

- **Identité** : jetons Keycloak (atoo-infra), vérifiés ici avec les clés
  publiques des realms. Rien à ajouter dans les jetons.
- **Droits du personnel** (Hébergement, message `staff.access.updated`) : les
  permissions `calls.answer` (décrocher, prendre son service) et
  `calls.manage` (configurer lignes et postes), par hôtel. Voir
  [notes-equipes/auth.md](notes-equipes/auth.md).

### Réservations (Hébergement, par messages)

Le service ne demande rien à Réservation au moment de l'appel : il tient sa
propre copie des séjours d'après les messages de la file
`communication.reservation-events` (exchange `atoo.reservation`,
atoo-contracts) :

| Message | Ce qu'il en retient |
| --- | --- |
| `reservation.confirmed` | la réservation existe pour le voyageur : hôtel, compte (`clientSubject`), dates, nom du contact (affiché sur le poste qui sonne) |
| `stay.checked_in` | les numéros de chambre (affichés sur le poste qui sonne) |
| `stay.checked_out` | séjour terminé : plus d'appel |
| `stay.departure_passed` | heure de départ passée : plus d'appel, même avant la fin du jour de départ |
| `stay.extended` | prolongation : appels rouverts jusqu'à la nouvelle heure de départ (sauf départ enregistré) |
| `reservation.cancelled`, `rejected`, `expired` | réservation fermée : plus d'appel, conversation en lecture seule |

- Seule une réservation **confirmée** (ou dont l'arrivée est connue) ouvre
  quoi que ce soit au voyageur. Sans compte (`clientSubject` nul), rien.
- Les dates sont jugées à l'heure de l'hôtel : `Africa/Abidjan` par défaut
  (aucun message ne donne encore le fuseau).
- Messages dans le désordre : le départ et la fermeture sont définitifs ;
  une confirmation plus ancienne que celle déjà reçue est ignorée.
- Un message incohérent (autre hôtel ou autre référence pour une même
  réservation, référence déjà portée par une autre, dates inversées) part en
  file d'erreur sans rien changer.

## 7. Codes d'erreur

| `code` | HTTP | Sens |
| --- | --- | --- |
| `INVALID_REQUEST` | 400 | Requête mal formée (référence, champ manquant). |
| `INVALID_LINE_SETTINGS` | 400 | Nom, délai, membres ou ligne de secours invalides. |
| `INVALID_RECEPTIONIST_SETTINGS` | 400 | Réglage du réceptionniste virtuel invalide (mode, plage, longueur des infos). |
| `OUTSIDE_CONTACT_WINDOW` | 403 | Hors de la fenêtre d'appel. |
| `NOT_A_RING_TARGET` | 403 | Ce poste n'a pas sonné pour cet appel. |
| `NOT_CALL_PARTICIPANT` | 403 | Pas celui qui a décroché, ou pas membre de la ligne (rappel). |
| `DEVICE_NOT_AUTHORIZED` | 403 | Poste inconnu, révoqué ou mauvais secret. |
| `STAY_NOT_FOUND` | 404 | Réservation introuvable (ou pas à ce voyageur). |
| `CALL_NOT_FOUND` | 404 | Appel introuvable (ou d'un autre hôtel / voyageur). |
| `LINE_NOT_FOUND` | 404 | Ligne introuvable (ou d'un autre hôtel). |
| `DEVICE_NOT_FOUND` | 404 | Poste introuvable (ou d'un autre hôtel). |
| `NO_ONE_ON_DUTY` | 409 | Personne de service : proposer un message. |
| `NO_GUEST_LINE` | 409 | L'hôtel n'a pas configuré de ligne d'entrée. |
| `CALL_IN_PROGRESS` | 409 | Un appel est déjà en cours pour ce séjour. |
| `CALL_ALREADY_ANSWERED` | 409 | Quelqu'un d'autre a décroché. |
| `CALL_NOT_RINGING` | 409 | L'appel ne sonne plus (annulé, manqué, terminé). |
| `CALL_NOT_ANSWERED` | 409 | Raccrocher un appel qui n'a pas été décroché. |
| `DUTY_NOT_ACTIVE` | 409 | Pas de service en cours : le reprendre. |
| `CALLBACK_NOT_AVAILABLE` | 409 | Pas de rappel à faire (pas manqué, ou déjà rappelé). |
| `CALLBACK_ALREADY_CLAIMED` | 409 | Un collègue s'occupe déjà du rappel. |
| `GUEST_WITHOUT_APP` | 409 | Le client de cette réservation n'a pas de compte Atoo : l'appeler par son numéro. |
| `TOO_MANY_CALLS` | 429 | Trop de tentatives, réessayer plus tard. |
| `API_RATE_LIMIT_EXCEEDED` | 429 | Limite générale du compte dépassée (toutes routes). L'en-tête `Retry-After` dit dans combien de secondes réessayer. |

Cette liste est figée par un test : un code ne change pas sans que le
contrat change avec lui.

## 8. Ce que le service conserve

Pour chaque appel : hôtel, ligne, réservation, voyageur, qui a sonné, qui a
décroché, horaires, durée, motif de fin, et plus tard des indicateurs de
qualité (délai, pertes). **Jamais la voix.**

## 9. La réception rappelle le voyageur (« Appeler dans l'appli »)

Depuis un appel **à rappeler** (manqué, ou message laissé au réceptionniste
virtuel), un membre de la ligne appelée fait sonner l'appli du voyageur.
L'appel garde le même modèle, avec `direction: "HotelToGuest"` (les autres
appels sont `"GuestToHotel"`). Vues voyageur et hôtel : champ `direction` ;
vue voyageur : `hotelName` ; vue hôtel : `placedBy`, `callbackOfCallId`.

| Route | Qui | Effet |
| --- | --- | --- |
| `POST /api/v1/communication/hotel/calls/{id}/callback/call` | membre de la ligne (`calls.answer`) | 201 `{ call, media }` : le rappel sonne 30 s chez le voyageur ; l'employé entre dans la salle tout de suite. L'appel `{id}` est pris en charge par lui (reste à « Marquer rappelé »). |
| `POST /api/v1/communication/client/calls/{id}/answer` | le voyageur de l'appel | `{ call, media }` : décroché, il rejoint la salle. |
| `POST /api/v1/communication/client/calls/{id}/decline` | le voyageur de l'appel | Refus : `Missed`, sans notification « manqué ». |
| `POST …/client/calls/{id}/hangup` | le voyageur | Pendant la sonnerie : comme un refus. |
| `POST …/hotel/calls/{id}/hangup` | l'employé qui appelle (seul) | Pendant la sonnerie : `Cancelled`, le téléphone du voyageur se tait. |

États : `Ringing` → `Answered` → `Ended`, ou `Ringing` → `Missed` (refus,
30 s sans réponse) / `Cancelled` (l'employé renonce). Pas de ligne de
secours ni de réceptionniste virtuel sur un rappel. Un rappel resté sans
réponse **n'est pas** lui-même « à rappeler » : l'appel d'origine le reste.

Garde-fous : appel de l'hôtel du jeton (sinon `CALL_NOT_FOUND`), employé
membre de la ligne (`NOT_CALL_PARTICIPANT`), rappel pas pris par un
collègue (`CALLBACK_ALREADY_CLAIMED`), séjour dans sa fenêtre d'appel
(`OUTSIDE_CONTACT_WINDOW`), un seul appel vivant par séjour
(`CALL_IN_PROGRESS`), au plus **3 rappels en 10 minutes** par séjour
(`TOO_MANY_CALLS`). Les rappels ne comptent pas dans les 5 essais du voyageur.

Temps réel : `CallIncoming` `{ callId, hotelName, reservationReference,
ringDeadline }` vers le voyageur ; `CallAnswered` va aussi à l'employé qui
appelle ; `CallEnded` à l'employé qui appelle même s'il n'y a pas eu de
décroché.

Push (commande `notification.send`, canal `PUSH`, vers `recipient.subject`),
`variables.type` :

- `INCOMING_CALL` (+ `callId`, `expiresAt`) : fait sonner. Notification
  l'envoie « données seules », priorité haute, durée de vie jusqu'à
  `expiresAt` ; l'appli ignore un push arrivé après.
- `CALL_ENDED` (+ `callId`) : l'employé a renoncé, l'appli arrête de sonner.
- `HOTEL_MISSED_CALL` (+ `callId`) : notification ordinaire « Appel manqué ·
  [hôtel] », avec Rappeler.

## 9 bis. Appeler depuis la fiche réservation

Le bouton « Appeler » de la fiche réservation de Business fait sonner
l'appli du voyageur sans appel manqué à rappeler :
`POST /api/v1/communication/hotel/reservations/{reference}/call`
(`calls.answer`), réponse 201 `{ call, media }`. Même appel
`HotelToGuest` qu'en section 9 (sonnerie 30 s, pushs, temps réel,
raccrocher), avec `callbackOfCallId: null`, rangé sur la ligne d'entrée
des voyageurs.

Quand : **dès la confirmation**, tant que le séjour est en cours ou à venir
(pas de limite « 3 jours avant » comme pour le voyageur), jusqu'à l'heure de
départ, le départ enregistré ou l'annulation.

Garde-fous : réservation de l'hôtel du jeton et confirmée (sinon
`STAY_NOT_FOUND`, référence inconnue ou mal formée comprise), client avec un
compte Atoo (`GUEST_WITHOUT_APP` : Business compose alors son numéro),
séjour pas terminé (`OUTSIDE_CONTACT_WINDOW`), ligne d'entrée configurée
(`NO_GUEST_LINE`), un seul appel vivant par séjour (`CALL_IN_PROGRESS`),
au plus **3 appels de l'hôtel en 10 minutes** par séjour, rappels compris
(`TOO_MANY_CALLS`). Pas besoin d'être membre d'une ligne : la permission
`calls.answer` suffit.
