# Contrat — Messages dans l'application

> Document de référence pour les équipes Client (mobile), Business (web),
> back-office et Hébergement. Même service, mêmes
> jetons et mêmes conventions que les appels ([contrat-appels.md](contrat-appels.md)).
>
> Statut : **implémenté** (contrat validé). Toute évolution passe par ce document.

---

## 1. Principe

Trois sortes de conversations, un seul mécanisme :

| Conversation | Entre | Combien | Pourquoi |
| --- | --- | --- | --- |
| **Séjour** | un voyageur ↔ son hôtel | une par réservation | Remplace WhatsApp et la tuile « Message » de Mon séjour. |
| **Support voyageur** | un voyageur ↔ l'équipe ATOO | une par voyageur | Remplace le WhatsApp du centre d'aide. |
| **Support hôtel** | un hôtel ↔ l'équipe ATOO | une par hôtel | L'hôtel joint ATOO sans quitter Business. |

Règles communes :

- **On écrit à une équipe, pas à une personne.** Le voyageur écrit à « Hôtel
  Ivoire — Réception » ou à « Support ATOO », jamais au compte personnel d'un
  employé. Chaque message garde en interne qui l'a écrit (traçabilité), mais
  le voyageur ne voit que le nom de l'équipe.
- **Texte seul au lancement** (2 000 caractères au plus). Photos et
  documents viendront ensuite, par un stockage de fichiers, pas par ce service.
- **Pas de modification ni de suppression** d'un message envoyé : en cas de
  litige (« l'hôtel m'avait promis… »), ce qui a été écrit fait foi.
- **Un message n'est jamais perdu sur un mauvais réseau** : l'application
  envoie un identifiant qu'elle choisit (`clientMessageId`). Si elle renvoie
  le même message faute de réponse, il n'est enregistré qu'une fois.

## 2. Qui peut lire et écrire

| Conversation | Côté voyageur | Côté hôtel | Côté ATOO |
| --- | --- | --- | --- |
| Séjour | le voyageur de la réservation | employés de l'hôtel avec `messages.reply` | **personne** (voir §6) |
| Support voyageur | ce voyageur | personne | agents ATOO (rôle `atoo-admin`) |
| Support hôtel | personne | employés de l'hôtel avec `messages.reply` | agents ATOO (rôle `atoo-admin`) |

Le propriétaire de l'hôtel (`owner: true` dans ses droits) a toutes les permissions hôtelières.
Une conversation qu'on n'a pas le droit de voir répond `404`, comme pour
les appels.

## 3. Quand peut-on écrire

- **Séjour** : dès que la réservation est **confirmée**. Le **voyageur** écrit
  jusqu'à l'**heure de départ** (`stay.departure_passed`) ou jusqu'au départ
  enregistré (`stay.checked_out`) ; une prolongation (`stay.extended`) rouvre
  jusqu'à la nouvelle heure. L'**hôtel** peut encore lui écrire **jusqu'à
  7 jours après le départ** (objet oublié, facture). Ensuite la conversation
  reste lisible, mais on ne peut plus y écrire. Annulée ou refusée : lisible,
  plus d'écriture. `canWrite` et `writableUntil` sont donnés pour le côté qui
  regarde.
- **Support** : toujours ouvert. Les horaires de réponse d'ATOO sont affichés
  par l'application, pas imposés par le service.

## 4. Lu / non lu

Chaque côté a un « dernier message lu ». Le voyageur voit « Vu » quand
**quelqu'un** de l'équipe a lu, l'hôtel voit « Vu » quand le voyageur a lu.
Pas d'accusé de lecture par employé : c'est une conversation avec une équipe.

Pour l'hôtel, une conversation est **« à traiter »** tant que le dernier
message vient du voyageur. C'est le compteur de la boîte de réception
Business.

## 5. Endpoints

Préfixe `/api/v1/communication`. Erreurs au format commun (`code`, `message`…),
en-tête `X-Trace-Id`, comme pour les appels.

### Voyageur (realm `client`, rôle `client`)

| Méthode | Route | Rôle |
| --- | --- | --- |
| `GET` | `/client/conversations` | Mes conversations (séjours et support), avec non lus. |
| `GET` | `/client/stays/{reference}/conversation` | La conversation de ce séjour (créée à la première demande). |
| `GET` | `/client/support/conversation` | Ma conversation avec le support ATOO. |
| `GET` | `/client/conversations/{id}/messages?before=…` | Messages, du plus récent au plus ancien, 50 par page. |
| `POST` | `/client/conversations/{id}/messages` | Envoyer : `{ clientMessageId, text, reservationReference? }`. |
| `POST` | `/client/conversations/{id}/read` | Marquer lu jusqu'à : `{ messageId }`. |

`reservationReference` n'a de sens que pour le support : « je vous écris à
propos de cette réservation ». Le service vérifie qu'elle appartient bien
au voyageur.

### Hôtel (realm `business`, rôle `hotel-staff`, permission `messages.reply`)

En-tête `X-Establishment-Id` obligatoire, comme pour les appels.

| Méthode | Route | Rôle |
| --- | --- | --- |
| `GET` | `/hotel/conversations?filter=to-handle` | Boîte de réception : conversations de séjour, à traiter d'abord. |
| `GET` | `/hotel/support/conversation` | Notre conversation avec ATOO. |
| `GET` | `/hotel/conversations/{id}/messages?before=…` | Messages. |
| `POST` | `/hotel/conversations/{id}/messages` | Répondre. |
| `POST` | `/hotel/conversations/{id}/read` | Marquer lu. |

### ATOO (application `atoo-backoffice`, rôle `atoo-admin`)

| Méthode | Route | Rôle |
| --- | --- | --- |
| `GET` | `/support/conversations?filter=to-handle&kind=guest\|hotel` | Conversations de support. |
| `GET` | `/support/conversations/{id}/messages?before=…` | Messages. |
| `POST` | `/support/conversations/{id}/messages` | Répondre. |
| `POST` | `/support/conversations/{id}/read` | Marquer lu. |

### Temps réel

**Un seul canal pour tout le service** : `/hubs/communication` (appels et
messages). Mêmes règles : jeton obligatoire, un seul sens, chacun ne reçoit
que le sien. Groupes : le voyageur ; les employés de l'hôtel qui ont
`messages.reply` sur l'hôtel désigné (`?establishmentId=`) ; les agents ATOO.

| Événement | Destinataires | Contenu |
| --- | --- | --- |
| `MessageReceived` | les deux côtés, chacun avec SA vue (l'auteur voit le message arriver sur ses autres appareils, ses collègues voient la réponse) | `{ conversationId, message }` |
| `ConversationRead` | l'autre côté | `{ conversationId, lastReadMessageId }` |

Côté hôtel, tous les employés connectés avec `messages.reply` reçoivent les
messages de leur hôtel ; côté ATOO, tous les agents connectés.

### Notifications push

Un message reçu application fermée doit faire vibrer le téléphone. Ce
service **ne connaît pas les téléphones** (les jetons Expo sont gérés avec
les comptes). Il publie un événement « nouveau message » (destinataire,
aperçu de 80 caractères, lien vers la conversation), et le service qui
détient les appareils envoie le push. **Voir §7 : à décider avec l'équipe.**

## 6. Confidentialité

- L'équipe ATOO **ne lit pas** les conversations entre un voyageur et son
  hôtel. Plus tard, en cas de litige, un voyageur ou un hôtel pourra
  « appeler ATOO dans la conversation » : l'accès sera alors explicite,
  limité à cette conversation et tracé.
- Le texte est stocké tel quel et affiché **comme du texte** (jamais
  interprété comme du HTML) par les applications.
- Durée de conservation : à fixer avec la conformité (proposition : 2 ans
  après le départ, puis suppression). Cadre : loi ivoirienne sur les données
  personnelles (ARTCI).

## 7. Ce que ce service attend des autres

### Authentification

- Permission hôtelière **`messages.reply`** dans les droits du personnel
  (Hébergement, `staff.access.updated`).
- Agents ATOO : rôle `atoo-admin` sur l'application `atoo-backoffice`, avec
  un second facteur exigé par Keycloak (à configurer dans atoo-infra).

### Réservations

La même copie des séjours que pour les appels (§6 du contrat des appels).
La conversation d'un séjour **s'ouvre à la confirmation** de la réservation :
avant (en attente, contre-proposition), le voyageur n'écrit pas à l'hôtel
par l'application. Une réservation annulée, refusée ou expirée après
confirmation garde sa conversation en lecture seule.

L'hôtel ne peut pas écrire le premier ; il répond. (Écrire en premier, par
exemple « votre chambre est prête », viendra plus tard.)

### Notifications

**Décision à prendre :** quel service envoie les push dans la nouvelle
architecture ? Ce service publiera l'événement ; il lui faut un destinataire.

## 8. Codes d'erreur (en plus de ceux des appels)

| `code` | HTTP | Sens |
| --- | --- | --- |
| `CONVERSATION_NOT_FOUND` | 404 | Conversation introuvable (ou pas la vôtre). |
| `CONVERSATION_CLOSED` | 409 | Lisible, mais on ne peut plus y écrire (voyageur après son heure de départ, séjour fini depuis 7 jours, annulé). |
| `MESSAGE_TOO_LONG` | 400 | Plus de 2 000 caractères. |
| `MESSAGE_EMPTY` | 400 | Message vide. |
| `TOO_MANY_MESSAGES` | 429 | Plus de 20 messages par minute. |
