# Note à l'équipe Hébergement (réservations)

**En bref :** le service Communication n'appelle plus votre API. Il apprend
les réservations par les messages que vous publiez déjà dans l'exchange
`atoo.reservation` (atoo-contracts). Rien de nouveau à développer chez vous,
seulement à respecter le contrat.

## Ce que Communication lit

File `communication.reservation-events` (créée et branchée par atoo-infra) :

| Message | Ce que Communication en fait |
| --- | --- |
| `reservation.confirmed` | ouvre au voyageur les appels (dans la plage de dates) et la conversation avec l'hôtel |
| `stay.checked_in` | affiche les numéros de chambre sur le poste qui sonne |
| `stay.checked_out` | plus d'appel ni de nouveau message du voyageur (historique lisible) ; l'hôtel peut encore lui écrire 7 jours |
| `stay.departure_passed` | idem, dès l'heure de départ passée (`departureAt`) ; un message plus ancien qu'une prolongation déjà reçue est ignoré |
| `stay.extended` | rouvre appels et messages jusqu'au nouveau `departureAt` (et nouvelle date de départ), sauf départ déjà enregistré |
| `reservation.cancelled`, `rejected`, `expired` | plus d'appel ; conversation en lecture seule |

Champs lus : `reservationId`, `reference`, `establishmentId`,
`clientSubject`, les dates, `confirmedAt` / `checkedInAt` / `checkedOutAt` /
`cancelledAt` / `departureAt`, `contact.name` et les `code` des chambres. Rien d'autre n'est
gardé (ni e-mail, ni téléphone, ni montants).

## Ce qui compte pour nous

- **`clientSubject`** doit être le compte Keycloak du voyageur (realm
  `client`). C'est lui qui décide qui peut appeler et écrire. Nul (réservation
  au comptoir, sans compte) : rien ne s'ouvre dans l'application.
- **Une réservation ne change jamais d'hôtel ni de référence.** Un message
  qui le ferait est refusé (file d'erreur `communication.reservation-events.dlq`).
- **Une référence n'appartient qu'à une réservation**, majuscules et
  minuscules confondues.
- **Dates modifiées** : republier `reservation.confirmed`. La plus récente
  (`occurredAt` de l'enveloppe) l'emporte.
- **Ordre** : pas besoin de garantir l'ordre de livraison. Le départ et la
  fermeture sont définitifs ; une arrivée connue avant la confirmation suffit.

## Décidé

La conversation avec l'hôtel s'ouvre **à la confirmation**. Avant (en
attente, contre-proposition), le voyageur n'écrit pas à l'hôtel par
l'application ; Communication n'a donc pas besoin de `reservation.created`
ni de `reservation.counter_offered`.

## Comment vérifier

Publier un `reservation.confirmed` de test pour un voyageur de test, puis,
avec son jeton :

```http
GET http://localhost:5080/api/v1/communication/client/stays/<référence>/conversation
Authorization: Bearer <jeton du voyageur>
```

200 si la réservation est la sienne et confirmée ; 404 `STAY_NOT_FOUND` sinon
(inconnue, pas confirmée ou à quelqu'un d'autre : même réponse).
