# Note : identité (Keycloak) et droits du personnel

**En bref :** le service vérifie lui-même les jetons Keycloak, avec les clés
publiques des realms. Il lui faut trois permissions dans les droits du
personnel, et un second facteur pour les agents ATOO.

## Keycloak (atoo-infra) : déjà en place

| Qui | Realm | Application (`azp`) | Rôle |
| --- | --- | --- | --- |
| Voyageur | `client` | `atoo-mobile` | `client` |
| Employé d'hôtel | `business` | `atoo-business` | `hotel-staff` |
| Agent ATOO | `business` | `atoo-backoffice` | `atoo-admin` |

Tout autre jeton est refusé (401) : comptes de service, `atoo-admin` venu
d'une autre application, jeton du back-office sans `atoo-admin`. Un agent
n'entre qu'aux conversations de support, jamais chez un hôtel ni chez un
voyageur.

## À faire (atoo-infra) : second facteur des agents

Un agent ATOO lit les conversations de support de tous les hôtels. Son
compte doit exiger un second facteur (OTP) dans le realm `business`, au
moins pour le rôle `atoo-admin`. Ce n'est pas encore configuré dans
`keycloak/realms/business-realm.json`. Le service ne le vérifie pas
lui-même : c'est à Keycloak de ne pas délivrer le jeton sans lui.

## Droits du personnel (Hébergement) : à faire, bloquant pour l'hôtel

Le service lit les droits dans le message `staff.access.updated` (exchange
`atoo.catalogue`, file `communication.catalogue-events`). Ce message doit
pouvoir porter :

| Permission | Pour | À qui |
| --- | --- | --- |
| `calls.answer` | décrocher, prendre son service | réception |
| `calls.manage` | configurer lignes et postes autorisés | gérants |
| `messages.reply` | lire et répondre aux messages des voyageurs | réception, gérants |

Le propriétaire (`owner: true`) les a d'office.

## Comment vérifier

```http
GET http://localhost:5080/api/v1/communication/session
Authorization: Bearer <jeton>
```

La réponse dit pour qui le service vous prend (`kind` : `GUEST`, `STAFF` ou
`AGENT`, `subject`). Puis, pour un employé :

```http
GET http://localhost:5080/api/v1/communication/hotel/calls
Authorization: Bearer <jeton>
X-Establishment-Id: <identifiant de l'hôtel>
```

200 avec la permission ; 403 `ESTABLISHMENT_ACCESS_DENIED` ou
`INSUFFICIENT_PERMISSION` sinon. En local, les outils de développement
donnent des jetons et des droits de test (README, « Outils de développement »).

## À décider ensemble

- **Push des messages** : qui enverra les push aux téléphones ? Ce service
  publierait un événement « nouveau message » (destinataire, aperçu de 80
  caractères, lien vers la conversation).
