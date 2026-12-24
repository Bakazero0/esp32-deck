# Cartes compatibles

Cartes sur lesquelles le firmware d'ESP32 Deck a été essayé. Le logiciel compare la carte branchée à cette liste
pendant le diagnostic (menu « ••• » → « Diagnostic de la carte… »).

Votre carte n'y est pas ? Faites le diagnostic avec la carte branchée, puis « Envoyer à SOSMika » :
si les tests réussissent, elle sera ajoutée ; sinon, le rapport sert à adapter le firmware.

| Carte | État | Puce | Flash | PSRAM | Tactile | Ajoutée le | Remarques |
|---|---|---|---|---|---|---|---|
| Guition ESP32-4848S040 | Validée | ESP32-S3 | 16 Mo | 8 Mo | GT911 911 | 2026-12-14 | Carte de référence du projet. Écran 480×480 ST7701 (réglages type 9), tactile GT911, port USB-série CH340. |

La liste lue par le logiciel est [cartes.json](cartes.json). Pour y ajouter une carte : `tools/add_board.py`.
