# Note à l'équipe back-office

**En bref :** le support ATOO répond aux voyageurs et aux hôtels **dans le
back-office**, à la place de WhatsApp. Une seule file, filtrable.

## À faire

1. **Compte agent** : rôle `atoo-admin` dans le realm `business`, connexion
   par l'application `atoo-backoffice` (déjà dans Keycloak, atoo-infra).
2. **File du support** : `GET /support/conversations?filter=to-handle&kind=guest|hotel`
   - `to-handle` : le dernier mot n'est pas à ATOO ;
   - `kind=guest` : voyageurs, `kind=hotel` : hôtels, absent : les deux.
3. **Conversation** : messages par pages de 50
   (`GET /support/conversations/{id}/messages?before=…`), répondre
   (`POST …/messages` avec un `clientMessageId`), marquer lu (`POST …/read`).
4. **Temps réel** : `@microsoft/signalr` sur `/hubs/communication`. Tous les
   agents connectés reçoivent `MessageReceived` pour le
   support.
5. Un message d'un voyageur peut citer **une de ses réservations**
   (`reservationReference`, déjà vérifiée par le service) : l'afficher comme
   lien vers la réservation.
6. Afficher le texte **comme du texte**, jamais comme du HTML.

## Ce que le support ne voit pas (voulu)

Les conversations **entre un voyageur et son hôtel** ne sont pas lisibles par
ATOO (le service répond « introuvable »). Plus tard, en cas de litige, un
voyageur ou un hôtel pourra inviter ATOO dans la conversation : accès
explicite, limité, tracé.

## Côté configuration

- Donnez-nous l'**adresse exacte** du back-office (CORS).
- Le second facteur des agents est exigé par Keycloak, pas par ce service :
  demandé à atoo-infra (voir [auth.md](auth.md)).
