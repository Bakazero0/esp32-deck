# Historique des versions

Les titres donnent la version du logiciel. Le firmware a son propre numéro, indiqué dans chaque section.

## 0.6.1

### Logiciel

- Ordre des pages : glissez une page dans la liste pour la déplacer, ou utilisez les flèches ▲▼ de la page sélectionnée. L'ordre des pages principales est celui dans lequel on les fait défiler sur l'appareil.
- Carte non détectée : si le pilote USB (CH340) manque sur l'ordinateur, l'application le signale et ouvre la page officielle de téléchargement. Si Windows indique un « Périphérique USB inconnu », elle conseille de changer de câble ou de port.

Le firmware reste en version 0.5.1.

## 0.6.0

### Logiciel

- Page de statistiques : « + Ajouter » → « Page de statistiques ». Elle affiche le temps de diffusion, le débit et le processeur utilisé par OBS, ainsi que les spectateurs, le dernier follow et le dernier sub de la chaîne Twitch.
- Liaison avec Twitch (« Régler… » à côté de Twitch) : un code à valider dans le navigateur, sans donner son mot de passe. ESP32 Deck peut seulement lire les followers et les abonnés.

### Firmware 0.5.1

- Affichage de la page de statistiques, avec des chiffres en grand. Un pseudo trop long passe en plus petit, sur deux ou trois lignes : même 25 caractères tiennent en entier.

## 0.5.0

### Logiciel

- Installation du firmware sur une carte neuve directement depuis l'application, sans Python ni ligne de commande. Elle est proposée quand une carte branchée n'a pas le firmware ESP32 Deck.
- Sauvegarde du contenu de la carte avant l'installation, et retour à une sauvegarde.

Le firmware reste en version 0.4.0.

## 0.4.0

Première version publique.

### Logiciel

- Éditeur visuel : grille 4×3 ou 3×3, pages, dossiers, glisser-déposer.
- Actions : programmes, sites, raccourcis clavier, commandes multimédia.
- Liaison avec OBS Studio et retours d'état sur les touches.
- Choix d'une application installée, avec son nom et son icône.
- Icône dans la zone de notification, lancement possible au démarrage de Windows.
- Installateur Windows ; mises à jour du logiciel et du firmware proposées dans l'application.

### Firmware 0.4.0

- Affichage des touches, des pages et des dossiers, navigation possible sans le PC.
- Configuration et icônes reçues par USB.
- Mise à jour par USB, avec retour à la version précédente en cas d'échec.
- Sans PC connecté, adresse de téléchargement de l'application et QR code.
