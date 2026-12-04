# Notes aux équipes — service Communication

Le service Communication (appels et messages dans l'application, en C#) est
prêt de son côté : plus de 360 tests, une démo de bout en bout en local, identité Keycloak et droits du
personnel comme les autres services C#. Pour
qu'il fonctionne avec le reste d'Atoo, chaque équipe a quelques points à
faire. Chaque note dit **quoi faire, comment vérifier, et ce qui reste à
décider**. Les détails techniques sont dans les deux contrats :
[appels](../contrat-appels.md) et [messages](../contrat-messages.md).

| Équipe | Note | Bloquant pour le premier test croisé ? |
| --- | --- | --- |
| Identité et droits (atoo-infra, Hébergement) | [auth.md](auth.md) | **Oui** : permissions `calls.*` et `messages.reply` dans `staff.access.updated` ; OTP des agents |
| Hébergement (réservations) | [reservation.md](reservation.md) | Non : messages déjà au contrat ; respecter `clientSubject` et les références |
| Atoo Client (mobile) | [client-mobile.md](client-mobile.md) | Non |
| Atoo Business (web) | [business-web.md](business-web.md) | Non : peut commencer avec les outils de développement |
| Back-office | [back-office.md](back-office.md) | Non |

**Ordre conseillé.** Droits du personnel d'abord. Business et le
back-office peuvent commencer tout de suite avec de vrais jetons du Keycloak local et des droits de test (README du service,
section « Outils de développement »). Les parcours du voyageur
s'essaient avec une réservation de test (`reservation`, `arrivee`…) et la
démo de bout en bout (`demo`).

**Deux décisions d'équipe en attente :**

1. **Qui envoie les notifications push** des messages (le service qui
   détient les jetons Expo des téléphones). Ce service publie déjà
   l'événement ; il lui faut un destinataire.
2. **Durée de conservation des messages** (proposition : 2 ans après le
   départ, puis suppression), à valider avec la conformité (loi ivoirienne
   sur les données personnelles, ARTCI).
