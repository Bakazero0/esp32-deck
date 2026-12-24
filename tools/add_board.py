"""Ajoute une carte a la liste des cartes compatibles, a partir d'un rapport de diagnostic.

    python tools/add_board.py rapport.txt --id diymalls-4848s040c-i --name "DIYmalls ESP32-4848S040C_I" --validee
    python tools/add_board.py --page        (regenere seulement docs/cartes.md)

Le rapport doit venir du logiciel 0.9.1 ou plus recent (ligne "Signature : {...}" dans la rubrique Compatibilite).
Met a jour docs/cartes.json (lu par le logiciel, en ligne et dans sa copie livree) et docs/cartes.md (la page lisible).
Rien n'est publie : il reste a commiter et pousser.
"""
import argparse
import datetime
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
CATALOG = ROOT / "docs" / "cartes.json"
PAGE = ROOT / "docs" / "cartes.md"
STATUS = {"validee": "Validée", "a-tester": "À tester"}


def read_report(path):
    text = Path(path).read_text(encoding="utf-8")
    match = re.search(r"^Signature : (\{.*\})\s*$", text, re.M)
    if not match:
        sys.exit("Pas de ligne « Signature : » dans ce rapport : il faut un rapport du logiciel 0.9.1 ou plus récent, "
                 "fait avec la carte connectée.")
    signature = json.loads(match.group(1))
    passed = "Tests guidés réussis" in text or "les tests guidés sont réussis" in text
    return signature, passed


def write_page(boards):
    lines = [
        "# Cartes compatibles",
        "",
        "Cartes sur lesquelles le firmware d'ESP32 Deck a été essayé. Le logiciel compare la carte branchée à cette liste",
        "pendant le diagnostic (menu « ••• » → « Diagnostic de la carte… »).",
        "",
        "Votre carte n'y est pas ? Faites le diagnostic avec la carte branchée, puis « Envoyer à SOSMika » :",
        "si les tests réussissent, elle sera ajoutée ; sinon, le rapport sert à adapter le firmware.",
        "",
        "| Carte | État | Puce | Flash | PSRAM | Tactile | Ajoutée le | Remarques |",
        "|---|---|---|---|---|---|---|---|",
    ]
    for b in boards:
        s = b["signature"]
        lines.append(f"| {b['name']} | {STATUS.get(b['status'], b['status'])} | {s['chip']} | {s['flashMb']} Mo | "
                     f"{s['psramMb']} Mo | {s['touch']} | {b['added']} | {b.get('notes') or ''} |")
    lines += ["", "La liste lue par le logiciel est [cartes.json](cartes.json). Pour y ajouter une carte : `tools/add_board.py`.", ""]
    PAGE.write_text("\n".join(lines), encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("report", nargs="?", help="rapport de diagnostic (.txt)")
    parser.add_argument("--id", help="identifiant court, ex. diymalls-4848s040c-i")
    parser.add_argument("--name", help="nom affiché, ex. « DIYmalls ESP32-4848S040C_I »")
    parser.add_argument("--validee", action="store_true", help="la carte marche (sinon : « à tester »)")
    parser.add_argument("--notes", help="remarques (écran, tactile, port USB…)")
    parser.add_argument("--signature", help="signature JSON, à la place du rapport")
    parser.add_argument("--page", action="store_true", help="regénérer seulement docs/cartes.md")
    args = parser.parse_args()

    catalog = json.loads(CATALOG.read_text(encoding="utf-8"))
    boards = catalog["boards"]
    if args.page:
        write_page(boards)
        print(f"{PAGE} regénérée ({len(boards)} carte(s))")
        return
    if not (args.report or args.signature) or not args.id or not args.name:
        parser.error("il faut le rapport (ou --signature), --id et --name")

    if args.signature:
        signature, passed = json.loads(args.signature), True
    else:
        signature, passed = read_report(args.report)
    name = args.name
    if args.validee and not passed:
        print("Attention : les tests guidés de ce rapport ne sont pas tous réussis.")

    status = "validee" if args.validee else "a-tester"
    entry = {"id": args.id, "name": name, "status": status, "added": datetime.date.today().isoformat()}
    if args.notes:
        entry["notes"] = args.notes
    entry["signature"] = {k: signature[k] for k in ("chip", "flashMb", "psramMb", "touch")}

    existing = next((b for b in boards if b["id"] == args.id), None)
    if existing:
        entry["added"] = existing["added"]
        if not args.notes and existing.get("notes"):
            entry = {**entry, "notes": existing["notes"], "signature": entry.pop("signature")}
        boards[boards.index(existing)] = entry
        print(f"Carte « {args.id} » mise à jour ({STATUS[status]})")
    else:
        twins = [b["name"] for b in boards if b["signature"] == entry["signature"]]
        if twins:
            print(f"Même signature que : {', '.join(twins)} (normal si seul l'écran ou le câblage diffère).")
        boards.append(entry)
        print(f"Carte « {name} » ajoutée ({STATUS[status]})")

    CATALOG.write_text(json.dumps(catalog, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    write_page(boards)
    print(f"Mis à jour : {CATALOG.relative_to(ROOT)} et {PAGE.relative_to(ROOT)}. Reste à commiter et pousser.")


if __name__ == "__main__":
    main()
