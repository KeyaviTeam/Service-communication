# Note à l'équipe Authentification

**En bref :** le service Communication vérifie lui-même les jetons d'accès
émis par Spring. Il a besoin de **deux claims** et de **trois permissions**
qui n'existent pas encore, et du **secret de développement** partagé.

## À faire (bloquant)

1. **Jeton employé : ajouter `establishmentPublicId`**, l'identifiant public
   (UUID) de l'hôtel de l'employé. Sans lui, un employé ne peut **rien** faire
   dans ce service. On n'utilise jamais l'identifiant interne
   (`establishmentId`) : entre services, uniquement des identifiants publics.
2. **`sub` = UUID public du compte, pour les trois types** (CLIENT, EMPLOYEE,
   BACKOFFICE). Un `sub` qui n'est pas un UUID (téléphone, identifiant
   numérique) est refusé.
3. **Nouvelles permissions**, dans le claim `permissions` (liste) :

   | Permission | Pour | À qui |
   | --- | --- | --- |
   | `calls.answer` | décrocher, prendre son service | réceptionnistes |
   | `calls.manage` | configurer lignes et postes autorisés | gérants |
   | `messages.reply` | lire et répondre aux messages des voyageurs | réceptionnistes, gérants |
   | `support.conversations` | répondre au support ATOO | rôles back-office `SUPPORT` et `ADMIN` |

   Le propriétaire (`isOwner: true`) a toutes les permissions hôtelières,
   comme chez vous.
4. **Partager la valeur de développement de `JWT_SECRET`** avec qui fait
   tourner le service Communication en local (jamais celle de production).

## Ce qui est déjà vérifié chez nous (aligné sur `JwtService.parseAny`)

HS256 uniquement · émetteur `atoo-backend` · expiration obligatoire (30 s de
tolérance) · `tokenType = ACCESS` (un jeton de rafraîchissement est refusé) ·
`principalType` parmi `CLIENT`, `EMPLOYEE`, `BACKOFFICE` · second facteur
exigé pour le back-office si `Atoo__Jwt__BackofficeMfaRequired=true` (claim
`mfa: true`).

## Comment vérifier

Avec un jeton émis par votre service en local :

```http
GET http://localhost:5080/api/v1/communication/session
Authorization: Bearer <jeton>
```

La réponse dit pour qui le service vous prend : `principalType`, `subject`
(le `sub`) et `establishmentId` (votre `establishmentPublicId`, vide s'il
manque). 401 = jeton refusé (secret, émetteur, type ou `sub`). Les
permissions se vérifient ensuite sur les routes elles-mêmes : 403 si elle
manque.

## Recommandé, non bloquant

- **Signature asymétrique (RS256/ES256 + JWKS).** Aujourd'hui chaque service
  qui vérifie les jetons détient le secret, donc pourrait aussi en fabriquer.
  Avec une clé publique, seul Spring signe. Ce service s'adaptera dès que
  vous la publierez.
- **Audience (`aud`)** : qu'un jeton destiné à un service n'en ouvre pas un autre.

## À décider ensemble

- **Push des messages** : les jetons Expo des téléphones sont gérés avec les
  comptes. Est-ce votre service qui enverra les push ? Ce service publierait
  un événement « nouveau message » (destinataire, aperçu de 80 caractères,
  lien vers la conversation).
