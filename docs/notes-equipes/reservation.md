# Note à l'équipe Réservation

**En bref :** quand un voyageur appelle son hôtel ou lui écrit, le service
Communication vous demande le séjour, **avec le jeton du voyageur**. Il ne
stocke aucune réservation. Il a besoin d'un seul endpoint.

## À faire (bloquant)

```http
GET /api/v1/booking/reservations/{reference}
Authorization: Bearer <jeton du voyageur>
```

- **200** seulement si la réservation **appartient au voyageur du jeton**.
  Sinon **404** (ou 403 : traités pareil). C'est vous qui décidez à qui elle
  est ; nous ne vous envoyons jamais un jeton « de service » tout-puissant.
- Doit répondre **pour toute réservation, y compris en attente ou en
  contre-proposition** : on peut écrire à l'hôtel avant la confirmation.
- Réponse en moins de **5 secondes** (au-delà, le voyageur voit « service
  indisponible, réessayez »).

Réponse attendue :

```json
{
  "reference": "ATOO-2026-000123",
  "establishmentPublicId": "6f1d2c3b-4a5e-4f60-8a7b-9c0d1e2f3a4b",
  "guestName": "Awa Traoré",
  "roomNumber": "204",
  "checkIn": "2026-12-10",
  "checkOut": "2026-12-12",
  "status": "CONFIRMED",
  "timeZone": "Africa/Abidjan"
}
```

| Champ | Obligatoire | Usage |
| --- | --- | --- |
| `reference` | oui | Doit être celle demandée, sinon la réponse est rejetée. |
| `establishmentPublicId` | oui | UUID public de l'hôtel (jamais l'identifiant interne). |
| `guestName` | oui | Affiché sur le poste qui sonne et dans la boîte de l'hôtel. |
| `checkIn`, `checkOut` | oui | `AAAA-MM-JJ`, dates locales de l'hôtel. |
| `status` | oui | Voir ci-dessous. |
| `roomNumber` | non | Affiché à la réception quand il est connu. |
| `timeZone` | non | Fuseau IANA de l'hôtel. Défaut : `Africa/Abidjan`. |

Le chemin est réglable de notre côté (`ReservationService__StayPath`) si le
vôtre diffère : dites-nous lequel.

## Statuts : à nous confirmer

Nous avons supposé ces valeurs (réglables sans changer le code) :

| Effet chez nous | Statuts supposés |
| --- | --- |
| Les **appels** sont ouverts (de 3 jours avant l'arrivée à la fin du jour de départ) | `CONFIRMED` |
| La conversation est **fermée** (lisible, plus d'envoi) | `REJECTED`, `CANCELLED`, `EXPIRED` |
| Tous les autres (demande, contre-proposition…) | messages ouverts, appels fermés |

**Question :** quels sont vos statuts réels, et leurs noms exacts ?

## Comment vérifier

Notre outil de démo contient un faux service qui répond exactement comme
attendu (`tools/Atoo.Communication.DevTools`, commande `reservation`) : vous
pouvez comparer ses réponses aux vôtres. Puis test croisé : votre service +
le nôtre en local, et notre scénario `demo` doit passer.

## Plus tard (non bloquant)

- **L'hôtel qui écrit en premier** (« votre chambre est prête ») demandera un
  endpoint de service à service pour retrouver une réservation sans le jeton
  du voyageur. Pas maintenant.
