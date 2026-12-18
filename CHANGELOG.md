# Historique des versions

Les titres donnent la version du logiciel. Le firmware a son propre numéro, indiqué dans chaque section.

## 0.7.0

### Logiciel

- Plusieurs actions sur une seule touche (« Plusieurs actions à la suite ») : raccourcis, programmes, commandes OBS… dans l'ordre, avec des attentes entre deux si besoin. Si une étape échoue, la suite n'est pas faite et le journal dit laquelle.
- Appui long : une deuxième action sur chaque touche, en gardant le doigt une demi-seconde. Sans action d'appui long, un appui un peu lent fait l'action normale (avant, il ne faisait rien).
- Exporter et importer un profil (menu « ••• » à côté du nom du profil) : un fichier .espdeck avec les pages, les touches et leurs images, à donner à quelqu'un ou à remettre sur un autre ordinateur. Le mot de passe OBS et la liaison Twitch n'en font pas partie. À l'import, l'ancien profil est gardé, et l'application signale les touches dont le programme n'est pas installé au même endroit.
- Minuteur pour OBS : des touches pour ajouter 5, 10, 15 ou 30 minutes (ou une autre durée), en retirer, régler une durée précise, démarrer ou mettre en pause, remettre à zéro. Le temps est écrit dans un fichier texte à afficher dans OBS (source « Texte (GDI+) », lecture depuis un fichier), au format de votre choix (hh:mm:ss, mm:ss…), avec un texte facultatif quand il est écoulé. La touche « Démarrer ou mettre en pause » montre le temps restant. Réglages : « Minuteur » à gauche de la fenêtre.

Le firmware reste en version 0.5.1.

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
