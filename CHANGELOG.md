# Historique des versions

Les titres donnent la version du logiciel. Le firmware a son propre numéro, indiqué dans chaque section.

## 0.10.0

### Logiciel

- Pages web : une page de l'appareil peut afficher une page internet, par exemple un guide de jeu à garder sous les yeux (menu « + Ajouter » → « Page web », ou « Nouvelle page web » sur une touche dossier). En arrivant sur la page, l'appareil attend 3 secondes (ou un toucher sur « Afficher maintenant ») avant de l'afficher : on peut glisser vers la page suivante sans l'ouvrir. Elle occupe alors tout l'écran : glisser fait défiler, toucher clique, un appui long revient aux touches. La page est ouverte par Microsoft Edge, sans fenêtre, en version mobile ; les publicités et leurs vidéos sont bloquées. L'adresse et la taille du texte (75 à 150 %) se règlent sous l'aperçu ; « Se connecter au site… » ouvre la page dans Edge pour s'y connecter ou accepter ses cookies, une fois pour toutes. Seul ce qui change à l'écran est envoyé : un défilement ne coûte que la bande découverte. Demande le firmware 0.7.0.

### Firmware 0.7.0

- Pages web : affichage des images envoyées par le PC (JPEG entier, ou mise à jour partielle avec décalage et bandes) et renvoi des gestes (commandes WEB_SHOW, WEB_FRAME, événement WEB_EVENT).

## 0.9.3

### Logiciel

- Au premier lancement, le logiciel demande, une seule fois, s'il peut envoyer chaque jour un signal anonyme à SOSMika pour savoir combien de personnes utilisent ESP32 Deck. Le signal ne contient qu'un numéro tiré au hasard et les versions du logiciel, de Windows et du firmware de la carte. Sans réponse « Oui », rien n'est envoyé. Le choix se change dans le menu « ••• » → « Envoyer un signal anonyme d'utilisation » ; le désactiver efface le numéro.

## 0.9.2

### Logiciel

- Signaler un bug ou proposer une idée (menu « ••• » → « Signaler un bug ou proposer une idée… ») : le message part directement à SOSMika, sans messagerie ni compte. Le journal de l'application peut être joint à un bug, un contact (pseudo Discord ou mail) peut être laissé pour une réponse, et « Voir exactement ce qui sera envoyé » montre le texte tel qu'il part. Si l'envoi échoue, « Envoyer par mail » prend le relais.
- Le rapport de diagnostic s'envoie de la même façon (« Envoyer à SOSMika »). L'envoi par mail reste possible.

## 0.9.1

### Logiciel

- Liste des cartes compatibles ([docs/cartes.md](docs/cartes.md)) : le diagnostic compare la carte branchée à cette liste (puce, flash, PSRAM, tactile) et dit si elle est reconnue. Une carte absente de la liste, ou qui échoue aux tests, est signalée dans le rapport, qui sert alors à la déclarer. La liste à jour est lue sur GitHub : une carte ajoutée est reconnue sans attendre une nouvelle version du logiciel.

## 0.9.0

### Logiciel

- Page automatique : une page peut s'ouvrir toute seule sur l'appareil quand un programme passe au premier plan (un jeu, OBS, Photoshop…), puis l'appareil revient à la page d'avant quand on le quitte. Réglage : menu « ••• » de la page → « Ouvrir avec un programme… », en choisissant parmi les programmes ouverts. Changer de page à la main sur l'appareil annule le retour.
- Musique en cours : la touche « Lecture / pause » montre le titre du morceau ou de la vidéo en cours (Spotify, YouTube dans le navigateur, lecteur vidéo…), en bleu pendant la lecture. C'est la lecture que Windows affiche dans son panneau du volume.
- Horloge de veille : en veille, l'écran peut afficher l'heure en grand et la date, au lieu de s'éteindre (« Veille de l'écran » → « Afficher l'heure en grand »). Toucher l'horloge rallume l'écran. Demande le firmware 0.6.0.
- Diagnostic de la carte (menu « ••• » → « Diagnostic de la carte… ») : si la carte marche mal, le logiciel prépare un rapport à envoyer (fichier sur le Bureau). Il contient les caractéristiques de la carte, un test des couleurs, un test du tactile qui repère un tactile inversé ou décalé, le journal de démarrage de la puce si le firmware ne répond pas, et le journal de l'application. Ni mot de passe, ni jeton, ni profil ; le nom de la session Windows est masqué. « Envoyer par mail » ouvre un mail prêt à envoyer à SOSMika, rapport joint avec une messagerie installée (Outlook, Thunderbird…), à joindre soi-même sinon.
- Le logiciel demande maintenant Windows 10 version 1809 ou plus récente.

### Firmware 0.6.0

- Horloge plein écran pour la veille (commande SET_CLOCK), avec de gros chiffres (police Inter, licence SIL OFL 1.1).
- Diagnostic (commande DIAG) : caractéristiques de la carte, mire de couleurs et de cibles à toucher, derniers messages, même ceux d'avant la connexion du PC. Le tactile compte ses appuis et ses lectures ratées, et un tactile introuvable est signalé au démarrage.

## 0.8.0

### Logiciel

- Actions Twitch sur les touches : poser un marqueur, créer un clip (son lien est dans le journal), envoyer un message dans le chat, lancer une pub (30 s à 3 min), changer le titre et/ou la catégorie (suggestions pendant la saisie). Si Twitch refuse (pas en direct, pub trop rapprochée, message en double…), le journal dit pourquoi.
- Ces actions demandent de nouvelles autorisations : une chaîne reliée avec une version précédente doit être reliée une nouvelle fois (« Régler… » de Twitch, bouton « Autoriser les actions »). Les statistiques continuent de marcher en attendant.
- Volume d'une application (jeu, Discord, Spotify, OBS…) : monter, baisser (pas réglable) ou couper le son d'une seule application, comme dans le mélangeur de volume de Windows. L'application se choisit parmi celles qui ont du son ouvert. La touche montre son niveau (« Discord 60% »), en rouge quand le son est coupé. Astuce : monter sur l'appui normal, couper sur l'appui long.
- Veille de l'écran : l'écran de l'appareil s'éteint (ou baisse à 10 %) quand l'ordinateur est verrouillé et/ou après un temps sans activité (clavier, souris ou touche du deck). Écran éteint, un toucher le rallume sans lancer la touche. Il se rallume aussi dès qu'on revient sur l'ordinateur. Réglages : « Veille de l'écran », sous la luminosité. Par défaut, l'écran s'éteint quand l'ordinateur est verrouillé. Pas besoin de mettre à jour le firmware.

Le firmware reste en version 0.5.1.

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
