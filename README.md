# ESP32 Deck

Un « Stream Deck » tactile à faire soi-même : un écran ESP32 à une trentaine d'euros, relié au PC en USB, et un logiciel pour configurer ses touches.

![L'éditeur d'ESP32 Deck](docs/images/editeur.png)

> 🚧 **Projet en cours.** La première version téléchargeable est en préparation. En attendant, il faut compiler le projet soi-même (voir plus bas).

## Ce qu'on peut faire

- **Lancer** un programme, y compris ceux du Microsoft Store, ou ouvrir un site. Si le programme est déjà ouvert, sa fenêtre revient au premier plan.
- **Envoyer** un raccourci clavier ou une commande multimédia (lecture, piste suivante, volume…).
- **Piloter OBS Studio** : scènes, enregistrement, direct, sources audio, caméra virtuelle. Les touches suivent l'état réel : scène active en bleu, enregistrement en rouge avec sa durée, micro coupé.
- **Organiser** ses touches en pages et en dossiers, avec une grille de 4×3 ou 3×3.
- **Personnaliser** chaque touche avec une icône de la bibliothèque, l'icône d'une application ou une image.

Tout se règle par glisser-déposer. Le logiciel reste ensuite dans la zone de notification.

## Matériel

Une seule carte est prise en charge : la **Guition ESP32-4848S040** (ESP32-S3, 16 Mo de flash, 8 Mo de PSRAM, écran tactile de 4 pouces en 480×480). Il faut aussi un câble USB-C qui transmet les données, pas seulement la charge.

Le logiciel fonctionne sous **Windows 10 et 11**. Il est écrit pour pouvoir être porté sur macOS, mais ce n'est pas encore fait.

## Installation depuis les sources

⚠️ Flasher la carte efface le programme qu'elle contient. Pour pouvoir y revenir, sauvegardez-le d'abord (remplacez `COM5` par votre port) :

```
python -m pip install esptool
python -m esptool --chip esp32s3 --port COM5 --baud 921600 read_flash 0 0x1000000 sauvegarde.bin
```

**Firmware**, avec [PlatformIO](https://platformio.org/). La première compilation peut prendre près d'une heure, car elle recompile ESP-IDF :

```
pio run -t upload
```

**Logiciel**, avec le [SDK .NET 10](https://dotnet.microsoft.com/download) :

```
dotnet run --project pc/src/EspDeck.App
```

La carte est détectée automatiquement.

## Connecter OBS

1. Dans OBS 28 ou plus récent : **Outils → Paramètres du serveur WebSocket → Activer le serveur WebSocket**.
2. Dans ESP32 Deck : **Régler…** à côté d'OBS, puis **Reprendre les réglages d'OBS**.

## Vos données

Le profil et les icônes sont dans `%APPDATA%\EspDeck`. Le mot de passe d'OBS y est chiffré avec votre compte Windows. La carte ne reçoit que l'apparence des touches : les actions restent sur le PC.

## Organisation du projet

| Dossier | Contenu |
|---|---|
| `src/`, `include/` | Firmware (Arduino, LVGL) |
| `pc/` | Logiciel (C#, Avalonia) et ses tests |
| `docs/protocole.md` | Protocole série entre la carte et le PC |
| `tools/` | Outils de développement (Python) |

L'historique des versions est dans [CHANGELOG.md](CHANGELOG.md).

## Remerciements

[LVGL](https://lvgl.io/), [Arduino_GFX](https://github.com/moononournation/Arduino_GFX), [ArduinoJson](https://arduinojson.org/), [pioarduino](https://github.com/pioarduino/platform-espressif32), [Avalonia](https://avaloniaui.net/) et [SkiaSharp](https://github.com/mono/SkiaSharp). Police [Montserrat](https://github.com/JulietaUla/Montserrat) (SIL OFL 1.1). Plusieurs icônes viennent de [Feather](https://feathericons.com/) (MIT).

## Licence

[MIT](LICENSE) — fait par SOSMika.

ESP32 Deck n'est affilié ni à Elgato, ni à OBS Studio, ni à Guition.
