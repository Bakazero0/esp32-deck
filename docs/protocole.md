# Protocole série ESP32 Deck — v1

Liaison entre l'appareil (Guition ESP32-4848S040) et le logiciel PC, sur le port
série du CH340.

## 1. Principes

- **L'appareil affiche, le PC agit.** L'appareil connaît l'apparence des touches
  et la navigation entre pages (dossiers, retour), ce qui fonctionne sans le PC.
  Il ne connaît pas les actions : il signale « touche X appuyée » et le PC
  exécute ce qui est configuré.
- **Tout passe par des fichiers.** La config d'affichage et les icônes sont des
  fichiers sur la flash de l'appareil (LittleFS). Le PC les envoie, puis demande
  un rechargement.
- **Débit** : 921 600 bauds, 8N1, sans contrôle de flux matériel.

## 2. Trames

Chaque trame est encodée en **COBS** et terminée par un octet `0x00`.
Après décodage COBS :

| Champ   | Taille | Description                                              |
|---------|--------|----------------------------------------------------------|
| type    | 1      | Type de message (voir §3)                                |
| seq     | 1      | Numéro de séquence (0–255, recopié dans la réponse)      |
| payload | n      | JSON UTF-8, ou binaire pour les blocs de données          |
| crc     | 2      | CRC-16/CCITT-FALSE de `type + seq + payload`, petit-boutiste |

- Trame invalide (CRC faux, trop courte) : ignorée sans réponse. Les messages
  texte du ROM au démarrage sont éliminés de la même façon.
- Taille maximale d'une trame décodée : 4 096 + 16 octets.
- L'appareil n'écrit **jamais** de texte libre sur le port série : ses logs
  passent par des trames `LOG`.

## 3. Messages

### PC → appareil

| Type   | Nom            | Payload                                          | Réponse      |
|--------|----------------|--------------------------------------------------|--------------|
| `0x01` | HELLO          | `{"proto":1}`                                    | INFO         |
| `0x02` | PING           | vide                                             | PONG         |
| `0x03` | DIAG           | vide, ou `{"screen":true}` / `{"screen":false}` pour afficher ou retirer la mire (firmware 0.6.0 et suivants) | DIAG_INFO |
| `0x10` | FILE_BEGIN     | `{"path":"/icons/a1b2.bin","size":27648,"sha256":"…"}` | ACK   |
| `0x11` | FILE_CHUNK     | binaire : `offset` (u32 LE) + données (≤ 4 096 o) | ACK         |
| `0x12` | FILE_END       | vide (l'appareil vérifie taille et SHA-256)       | ACK          |
| `0x13` | FILE_DELETE    | `{"path":"…"}`                                   | ACK          |
| `0x14` | FILE_LIST      | `{"dir":"/icons","offset":0}`                    | FILES        |
| `0x15` | RELOAD         | vide (relit `/config.json` et redessine)          | ACK          |
| `0x20` | SET_STATE      | voir §5                                          | ACK          |
| `0x21` | SET_BRIGHTNESS | `{"value":70}` (0–100)                           | ACK          |
| `0x22` | SHOW_PAGE      | `{"page":"stream"}`                              | ACK          |
| `0x23` | SET_STATS      | voir §5 bis (firmware 0.5.0 et suivants)         | ACK          |
| `0x24` | SET_CLOCK      | voir §5 ter (firmware 0.6.0 et suivants)         | ACK          |
| `0x40` | WEB_SHOW       | `{"show":true}` / `{"show":false}`, voir §5 quater (firmware 0.7.0 et suivants) | ACK |
| `0x41` | WEB_FRAME      | binaire, voir §5 quater                          | aucune       |
| `0x30` | OTA_BEGIN      | `{"size":1534208,"sha256":"…","version":"0.4.0"}` | ACK         |
| `0x31` | OTA_CHUNK      | binaire : `offset` (u32 LE) + données (≤ 4 096 o) | ACK         |
| `0x32` | OTA_END        | vide (vérifie, active la partition, redémarre)    | ACK          |
| `0x33` | OTA_ABORT      | vide                                             | ACK          |

### Appareil → PC

| Type   | Nom     | Payload                                                       |
|--------|---------|---------------------------------------------------------------|
| `0x81` | INFO    | `{"proto":1,"fw":"0.5.0","features":["stats"],"board":"4848S040","screen":[480,480],"fsFree":9437184,"configSha256":"…"}` — `features` : ce que le firmware sait faire en plus du protocole de base |
| `0x82` | PONG    | vide                                                          |
| `0x83` | ACK     | `{"ok":true}` ou `{"ok":false,"err":"sha_mismatch"}`           |
| `0x85` | DIAG_INFO | puce, mémoire, cause du dernier démarrage, écran, tactile (adresse, identifiant, résolution, appuis, erreurs), stockage, partition et 16 derniers messages de log : voir `sendDiag` dans `src/main.cpp` |
| `0x84` | FILES   | `{"files":[{"path":"/icons/a1b2.bin","size":12300}],"next":50}` — 50 fichiers max par réponse, `next` = `offset` suivant ou `null` |
| `0x90` | BUTTON  | `{"page":"stream","btn":"mic","ev":"click"}` — `ev` : `down`, `up`, `click` (appui court), `long`, `wake` (horloge touchée, `btn` vide), `diag` (mire touchée, avec `x` et `y`) |
| `0x91` | PAGE    | `{"page":"apps"}` (navigation faite sur l'appareil)            |
| `0x92` | WEB_EVENT | gestes sur une page web et images affichées, voir §5 quater |
| `0x9F` | LOG     | `{"lvl":"W","msg":"…"}`                                        |

Codes d'erreur (`err`) : `bad_json`, `bad_offset`, `no_space`, `sha_mismatch`,
`not_found`, `busy`, `ota_failed`, `unsupported`, `proto`, `not_web`.

Les touches « dossier » (`nav`) et la touche retour sont gérées sur l'appareil :
elles n'envoient pas de `BUTTON`, seulement `PAGE`. Le PC exécute normalement
les actions sur `click` ; `down`/`up` servent aux actions maintenues
(push-to-talk) et `long` à une action secondaire.

## 4. Échanges types

**Connexion**
1. Le PC ouvre le port, attend 300 ms, envoie `HELLO`.
2. L'appareil répond `INFO`. Si `proto` diffère, le PC propose une mise à jour
   du firmware et n'envoie rien d'autre.
3. Si `configSha256` diffère de la config locale, le PC envoie les fichiers
   manquants puis `RELOAD`.
4. Le PC envoie `PING` toutes les 2 s. Sans `PING` pendant 6 s, l'appareil
   considère le PC déconnecté : il efface les retours d'état et affiche
   « PC déconnecté » dans la barre du haut.

**Envoi d'un fichier** (config, icône)
- `FILE_BEGIN` → `ACK`, puis `FILE_CHUNK` un par un, chacun attendant son `ACK`,
  puis `FILE_END` → `ACK`.
- Le fichier est écrit sous un nom temporaire et renommé seulement si le
  SHA-256 est bon : une coupure ne laisse jamais de fichier à moitié écrit.
- Délai d'attente d'un `ACK` : 1 s, 3 tentatives (même `seq`), puis abandon.
- Débit mesuré : ~27 Ko/s (limité par l'écriture LittleFS), soit ~0,45 s par
  icône de 64×64.

**Mise à jour du firmware** : même principe avec `OTA_*`, écrit dans la
partition OTA inactive (~20 s pour 1,5 Mo). Après `OTA_END` l'appareil
redémarre sur la nouvelle version, qui ne se déclare valide qu'après avoir
affiché son interface et reçu un `HELLO`. Sinon, au redémarrage suivant, il
revient à l'ancienne version. Le retour arrière d'ESP-IDF est bien activé dans
le bootloader Arduino (`CONFIG_BOOTLOADER_APP_ROLLBACK_ENABLE`) ; le firmware
doit redéfinir `verifyRollbackLater()` pour valider lui-même la nouvelle version.

L'application trouve le firmware publié dans `firmware.json`, joint à chaque
version sur GitHub : `version`, `board`, `proto`, `file`, `size`, `sha256`. Elle
ne le propose que si la carte et le protocole correspondent, et vérifie le
fichier téléchargé avant de l'envoyer. Pour essayer une version avant de la
publier, la variable `ESPDECK_UPDATE_URL` remplace l'adresse de recherche
(adresse d'un dossier, terminée par `/`).

## 5. Retours d'état (SET_STATE)

Le PC pilote l'apparence d'une touche selon l'état réel (micro coupé, OBS en
direct, scène active…). Tous les champs sauf `btn` sont facultatifs ; seuls les
champs présents sont modifiés :

```json
{"btn":"rec","style":"alert","label":"Rec 00:12","icon":"/icons/9f3e….bin"}
{"btn":"rec","clear":true}
```

- `style` : `normal`, `accent` (bleu, ex. scène active), `alert` (rouge).
- `label` / `icon` vides : on revient au libellé / à l'icône de la config.
- `clear` : retire toute surcharge de la touche.
- Les états sont effacés à la déconnexion et au `RELOAD`.

## 5 bis. Page de statistiques (SET_STATS)

Une page qui a un champ `stats` dans la config n'affiche pas de touches mais
jusqu'à 6 cases (2 colonnes × 3 rangées) : le nom de la statistique en petit,
sa valeur en grand. Le PC envoie les valeurs qui ont changé :

```json
{"items":[{"id":"time","value":"1:23:05","style":"alert"},{"id":"viewers","value":"42","style":"normal"}]}
```

- `style` : `normal`, `muted` (gris, valeur absente), `accent`, `alert`.
- Sans valeur reçue, une case affiche « — ». Les valeurs sont effacées à la
  déconnexion et au `RELOAD`.
- Une valeur trop longue pour sa case défile.
- Une page de statistiques ouverte depuis un dossier n'a pas de touche retour :
  son titre (« ‹ Statistiques ») en sert.
- Le PC n'envoie `SET_STATS` que si `INFO.features` contient `stats` ; un ancien
  firmware répond `proto` et affiche la page vide.

## 5 ter. Horloge de veille (SET_CLOCK)

Pendant la veille, le PC peut couvrir l'écran d'une horloge : l'heure en
grand, la date en dessous. Il renvoie le texte à chaque changement de minute :

```json
{"show":true,"time":"21:47","date":"lundi 21 décembre"}
```

- `{"show":false}` retire l'horloge. Elle disparaît aussi à la déconnexion.
- La police de l'heure ne contient que les chiffres, `:` et l'espace.
- Toucher l'horloge envoie `BUTTON` avec `"ev":"wake"` : le PC rallume l'écran
  et retire l'horloge. Les touches dessous ne reçoivent rien.
- Le PC n'envoie `SET_CLOCK` que si `INFO.features` contient `clock`.

## 5 quater. Page web (WEB_SHOW, WEB_FRAME, WEB_EVENT)

Une page web est affichée par le PC (Microsoft Edge sans fenêtre) ; l'appareil
ne reçoit que des images de 480 × 480 et renvoie les gestes. L'adresse reste
dans le profil du PC.

- Quand l'appareil arrive sur une page `"web":true` (§6), il montre un écran
  d'attente et envoie `PAGE` comme d'habitude. Le PC répond `WEB_SHOW`
  `{"show":true}` : l'appareil réserve sa mémoire d'image (`no_space` sinon) et
  reçoit les images sans les montrer. L'écran d'attente affiche un compte à
  rebours de 3 s et « Afficher maintenant » : la page n'occupe l'écran qu'à la
  fin du compte, ou quand on touche l'écran, pour pouvoir glisser vers la page
  suivante sans l'ouvrir. Si l'écran d'attente avait été touché avant, la page
  s'affiche dès `WEB_SHOW`. `not_web` : l'appareil a déjà quitté la page.
  `{"show":false}` rend l'écran aux touches.
- Tant que la page web est montrée, l'interface des touches est suspendue ;
  elle revient au changement de page, à l'horloge de veille, à une mise à jour
  et à la déconnexion.

**WEB_FRAME** — une image découpée en parties envoyées sans attendre de
réponse : `id` (u16 LE), `total` (u32 LE, taille de l'image entière), `offset`
(u32 LE) puis les données. Les parties d'une image arrivent dans l'ordre ; une
partie manquante fait abandonner l'image (`"err":"lost"`). 192 Kio au plus.
L'image entière est :

- soit un JPEG de 480 × 480 (commence par `FF D8`), qui remplace l'écran ;
- soit une mise à jour partielle : `"W2"`, décalage (i16 LE), nombre de bandes
  (u8), puis pour chaque bande `y` (u16 LE), hauteur (u16 LE) et taille (u32
  LE), et enfin les JPEG des bandes (480 de large) l'un après l'autre.
  L'appareil décale d'abord l'image affichée (décalage > 0 : le contenu monte
  de ce nombre de lignes), puis dessine les bandes. Le PC n'envoie que ce qui
  a changé : un défilement ne coûte que la bande découverte.

Le PC attend `shown` avant d'envoyer l'image suivante.

**WEB_EVENT** (appareil → PC), champ `ev` :

| `ev`     | Champs | Sens |
|----------|--------|------|
| `shown`  | `id`, `bytes`, `rx`, `dec`, `draw` (ms), `bands`, `err` si échec (`lost`, `format`, `short`, `header`, `size`, `decode`) | image reçue et affichée |
| `scroll` | `dx`, `dy` (pixels glissés depuis le dernier envoi), `x`, `y` | doigt qui glisse (au plus toutes les 40 ms) |
| `tap`    | `x`, `y` | appui court sans glisser |
| `exit`   | — | appui long (1 s) sans bouger : l'appareil revient à la page parente, ou à l'écran d'attente |

- Le PC n'envoie `WEB_SHOW` que si `INFO.features` contient `web`.

## 6. Fichiers sur l'appareil

**`/config.json`** — affichage et navigation uniquement (les actions restent
dans le profil côté PC) :

```json
{
  "version": 1,
  "grid": "4x3",
  "brightness": 70,
  "startPage": "stream",
  "pages": [
    {
      "id": "stream",
      "name": "Stream",
      "buttons": [
        {"pos": 0, "id": "jeu",  "label": "Jeu",  "icon": "/icons/a1b2.bin"},
        {"pos": 11, "id": "apps", "label": "Apps", "icon": "/icons/c3d4.bin", "nav": "apps"}
      ]
    },
    {"id": "apps", "name": "Apps", "parent": "stream", "buttons": []}
  ]
}
```

- `grid` : `3x3` ou `4x3`.
- `stats` (facultatif) : `[{"id":"time","name":"Temps de diffusion"}, …]`, 6
  au plus. La page devient une page de statistiques (§5 bis) et `buttons` est vide.
- `web` (facultatif) : `true` pour une page web (§5 quater) ; `buttons` est vide.
- `nav` : la touche ouvre une page localement (dossier). Les pages qui ont un
  `parent` reçoivent automatiquement une touche retour en position 0.

**`/icons/<sha256 court>.bin`** — icônes déjà converties par le PC, prêtes à
afficher (pas de décodage PNG sur l'appareil) :

| Champ   | Taille | Description                              |
|---------|--------|------------------------------------------|
| magic   | 4      | `DKI1`                                   |
| width   | 2      | u16 LE                                   |
| height  | 2      | u16 LE                                   |
| format  | 1      | `1` = RGB565 + alpha 8 bits (3 o/pixel)  |
| réservé | 3      | 0                                        |
| pixels  | w×h×3  | RGB565 petit-boutiste (2 o) puis alpha (1 o) |

Taille d'icône : 64×64 en 4×3, 80×80 en 3×3 (~12 Ko et ~19 Ko), affichée
au-dessus du libellé. 160×160 maximum. Le nom de fichier vient du contenu
(début du SHA-256) : une icône identique n'est jamais renvoyée.

**Table de partitions (16 Mo)** à remplacer par une table dédiée :

| Partition | Taille  |
|-----------|---------|
| nvs       | 20 Ko   |
| otadata   | 8 Ko    |
| app0      | 3 Mo    |
| app1      | 3 Mo    |
| littlefs  | ~9,9 Mo |
