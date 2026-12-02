# Notes aux équipes — service Communication

Le service Communication (appels et messages dans l'application, en C#) est
prêt de son côté : 300 tests, démonstration de bout en bout en local. Pour
qu'il fonctionne avec le reste d'Atoo, chaque équipe a quelques points à
faire. Chaque note dit **quoi faire, comment vérifier, et ce qui reste à
décider**. Les détails techniques sont dans les deux contrats :
[appels](../contrat-appels.md) et [messages](../contrat-messages.md).

| Équipe | Note | Bloquant pour le premier test croisé ? |
| --- | --- | --- |
| Authentification (Spring) | [auth.md](auth.md) | **Oui** : claims et permissions dans les jetons |
| Réservation (Spring) | [reservation.md](reservation.md) | **Oui** : un endpoint de lecture du séjour |
| Atoo Client (mobile) | [client-mobile.md](client-mobile.md) | Non : peut commencer avec l'outil de démo |
| Atoo Business (web) | [business-web.md](business-web.md) | Non : idem |
| Back-office | [back-office.md](back-office.md) | Non |

**Ordre conseillé.** Auth et Réservation d'abord ; dès qu'ils sont prêts en
local, on fait un test croisé (leurs services + celui-ci). Les applications
peuvent commencer tout de suite : l'outil de démo du service fournit un faux
service Réservation et des jetons de test (README du service, section
« Tester en local sans Spring »).

**Deux décisions d'équipe en attente :**

1. **Qui envoie les notifications push** des messages (le service qui
   détient les jetons Expo des téléphones). Ce service publie déjà
   l'événement ; il lui faut un destinataire.
2. **Durée de conservation des messages** (proposition : 2 ans après le
   départ, puis suppression), à valider avec la conformité (loi ivoirienne
   sur les données personnelles, ARTCI).
