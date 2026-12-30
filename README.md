# ESP32 Deck

Un « Stream Deck » tactile à faire soi-même : un écran ESP32 à une trentaine d'euros, relié au PC en USB, et un logiciel pour configurer ses touches.

![L'éditeur d'ESP32 Deck](docs/images/editeur.png)

**[Télécharger la dernière version](https://github.com/Bakazero0/esp32-deck/releases/latest)** (Windows, fichier `EspDeck-win-Setup.exe`)

Présentation du projet : **[deck.fevaldes.fr](https://deck.fevaldes.fr)**

## Ce qu'on peut faire

- **Lancer** un programme, y compris ceux du Microsoft Store, ou ouvrir un site. Si le programme est déjà ouvert, sa fenêtre revient au premier plan.
- **Envoyer** un raccourci clavier ou une commande multimédia (lecture, piste suivante, volume…).
- **Régler le volume d'une seule application** (jeu, Discord, Spotify…) : la touche montre son niveau, en rouge quand le son est coupé.
- **Piloter OBS Studio** : scènes, enregistrement, direct, sources audio, caméra virtuelle. Les touches suivent l'état réel : scène active en bleu, enregistrement en rouge avec sa durée, micro coupé.
- **Agir sur Twitch** : marqueur, clip, message dans le chat, pub, titre et catégorie.
- **Suivre son stream** sur une page de statistiques : durée et débit d'OBS, spectateurs, dernier follow et dernier sub Twitch.
- **Garder une page web sous les yeux**, un guide de jeu par exemple : elle s'affiche sur tout l'écran, défile au doigt et se clique, sans les publicités. Un appui long ramène aux touches.
- **Afficher un minuteur dans OBS** : ajouter 5, 10, 15 ou 30 minutes d'une touche, format au choix (hh:mm:ss…).
- **Enchaîner plusieurs actions** sur une touche, et en mettre une deuxième sur l'appui long.
- **Organiser** ses touches en pages et en dossiers, avec une grille de 4×3 ou 3×3.
- **Personnaliser** chaque touche avec une icône de la bibliothèque, l'icône d'une application ou une image.
- **Partager son profil** en un fichier, à importer sur un autre PC.
- **Mettre l'écran en veille** quand le PC est verrouillé ou inactif.

Tout se règle par glisser-déposer. Le logiciel reste ensuite dans la zone de notification.

## Matériel

La carte de référence est la **Guition ESP32-4848S040** (ESP32-S3, 16 Mo de flash, 8 Mo de PSRAM, écran tactile de 4 pouces en 480×480). Les cartes déjà essayées sont dans la [liste des cartes compatibles](docs/cartes.md) ; pour une autre carte, le diagnostic du logiciel prépare un rapport qui permet de l'y ajouter. Il faut aussi un câble USB-C qui transmet les données, pas seulement la charge.

Pour poser l'écran sur un bureau, ce support imprimé en 3D est conçu pour cette carte : [Support de bureau pour écran tactile Guition 4848s040](https://makerworld.com/fr/models/2327976-touch-screen-desktop-stand-for-guition-4848s040), par cardboxed. Il se télécharge sur MakerWorld, sous la licence de son auteur.

Le logiciel fonctionne sous **Windows 10 et 11**. Il est écrit pour pouvoir être porté sur macOS, mais ce n'est pas encore fait.

## Installation

### 1. Le logiciel

Lancez `EspDeck-win-Setup.exe`. Il n'est pas signé, donc Windows peut afficher un avertissement : **Informations complémentaires → Exécuter quand même**.

### 2. La carte, la première fois

Branchez la carte et ouvrez le logiciel. Elle n'a pas encore le bon firmware : cliquez sur **Installer le firmware…**.

⚠️ L'installation remplace tout ce que contient la carte. Le logiciel propose donc d'en faire d'abord une sauvegarde, ce qui prend environ 4 minutes. Gardez ce fichier pour vous : il peut contenir des mots de passe Wi-Fi.

La carte est ensuite reconnue automatiquement. Pour lui rendre son contenu d'origine : menu **•••** → **Installer ou restaurer une carte…** → **Une sauvegarde de la carte**.

## Mises à jour

Le logiciel cherche les nouvelles versions sur GitHub, pour lui-même et pour la carte, et vous laisse choisir quand les installer. Si un nouveau firmware ne démarre pas, la carte revient seule au précédent.

Le menu **•••** en haut de la fenêtre permet de lancer une recherche et d'activer le démarrage avec Windows.

## Compiler soi-même

**Firmware**, avec [PlatformIO](https://platformio.org/). La première compilation peut prendre près d'une heure, car elle recompile ESP-IDF :

```
pio run -t upload
```

**Logiciel**, avec le [SDK .NET 10](https://dotnet.microsoft.com/download) :

```
dotnet run --project pc/src/EspDeck.App
```

**Version complète** (installateur et firmware, dans `release/`) : `python tools/release.py`

## Connecter OBS

1. Dans OBS 28 ou plus récent : **Outils → Paramètres du serveur WebSocket → Activer le serveur WebSocket**.
2. Dans ESP32 Deck : **Régler…** à côté d'OBS, puis **Reprendre les réglages d'OBS**.

## Vos données

Le profil et les icônes sont dans `%APPDATA%\EspDeck`. Le mot de passe d'OBS y est chiffré avec votre compte Windows. La carte ne reçoit que l'apparence des touches : les actions restent sur le PC. Les pages web sont ouvertes par Microsoft Edge avec un profil à part (`%APPDATA%\EspDeck\navigateur`) : vos connexions aux sites y restent, sans toucher à votre Edge habituel.

Au premier lancement, le logiciel demande s'il peut envoyer un **signal anonyme d'utilisation**, une fois par jour, pour que SOSMika sache combien de personnes s'en servent. Ce signal contient seulement un numéro tiré au hasard à l'installation et les versions du logiciel, de Windows et du firmware de la carte ; aucune adresse IP n'est gardée. Sans accord, rien n'est envoyé. Le choix se change dans le menu **•••** → **Envoyer un signal anonyme d'utilisation**, et le désactiver efface le numéro.

## Organisation du projet

| Dossier | Contenu |
|---|---|
| `src/`, `include/` | Firmware (Arduino, LVGL) |
| `pc/` | Logiciel (C#, Avalonia) et ses tests |
| `docs/cartes.json` | Liste des cartes compatibles, lue par le logiciel ([page lisible](docs/cartes.md)) |
| `docs/protocole.md` | Protocole série entre la carte et le PC |
| `tools/` | Outils de développement (Python) |

L'historique des versions est dans [CHANGELOG.md](CHANGELOG.md).

## Remerciements

[LVGL](https://lvgl.io/), [Arduino_GFX](https://github.com/moononournation/Arduino_GFX), [ArduinoJson](https://arduinojson.org/), [pioarduino](https://github.com/pioarduino/platform-espressif32), [Avalonia](https://avaloniaui.net/) et [SkiaSharp](https://github.com/mono/SkiaSharp). La lecture et l'écriture des cartes utilisent [esp-flasher-stub](https://github.com/espressif/esp-flasher-stub) d'Espressif (Apache 2.0 ou MIT). Police [Montserrat](https://github.com/JulietaUla/Montserrat) (SIL OFL 1.1). Plusieurs icônes viennent de [Feather](https://feathericons.com/) (MIT).

## Licence

[MIT](LICENSE) — fait par SOSMika.

ESP32 Deck n'est affilié ni à Elgato, ni à OBS Studio, ni à Guition.
