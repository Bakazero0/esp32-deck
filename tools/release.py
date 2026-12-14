"""Prepare une version a publier dans release/<version>/ (rien n'est envoye sur GitHub).

    python tools/release.py            compile, teste et emballe le logiciel et le firmware
    python tools/release.py --notes    affiche seulement les notes de version

Numeros de version : <Version> dans EspDeck.App.csproj et FW_VERSION dans src/main.cpp.
Les notes viennent de la section du meme numero dans CHANGELOG.md.

Contenu produit :
    EspDeck-win-Setup.exe, *.nupkg, releases.win.json...   installateur et mises a jour (Velopack)
    esp32-deck-firmware-X.bin, firmware.json               firmware propose par l'application
    esp32-deck-firmware-X-complet.bin                      image entiere, pour une carte vierge (adresse 0x0)
"""
import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PC = ROOT / "pc"
APP = PC / "src" / "EspDeck.App"
FIRMWARE = ROOT / ".pio" / "build" / "esp32-4848s040"
APP_PARTITION = 0x300000


def find(pattern, path):
    match = re.search(pattern, path.read_text(encoding="utf-8"), re.M)
    if not match:
        sys.exit(f"version introuvable dans {path}")
    return match.group(1)


def notes_for(version):
    text = (ROOT / "CHANGELOG.md").read_text(encoding="utf-8")
    match = re.search(rf"^## {re.escape(version)}\b.*?\n(.*?)(?=^## |\Z)", text, re.M | re.S)
    if not match:
        sys.exit(f"pas de section « ## {version} » dans CHANGELOG.md")
    return match.group(1).strip() + "\n"


def run(*command, cwd=ROOT):
    print(">", *command, flush=True)
    subprocess.run([str(c) for c in command], cwd=cwd, check=True)


def tool(name, fallback):
    return shutil.which(name) or fallback


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser()
    parser.add_argument("--notes", action="store_true")
    args = parser.parse_args()

    version = find(r"<Version>(.+?)</Version>", APP / "EspDeck.App.csproj")
    fw_version = find(r'^static const char \*FW_VERSION = "([\d.]+)";', ROOT / "src" / "main.cpp")
    proto = int(find(r"ProtocolVersion = (\d+)", PC / "src" / "EspDeck.Core" / "Protocol" / "DeckClient.cs"))
    fw_proto = int(find(r"VERSION = (\d+)", ROOT / "src" / "protocol.h"))
    if proto != fw_proto:
        sys.exit(f"protocoles differents : application {proto}, firmware {fw_proto}")
    notes = notes_for(version)
    if args.notes:
        print(notes)
        return

    dotnet = Path(os.environ.get("ProgramFiles", "")) / "dotnet" / "dotnet.exe"
    dotnet = dotnet if dotnet.exists() else tool("dotnet", "dotnet")
    pio = tool("pio", Path.home() / ".platformio" / "penv" / "Scripts" / "pio.exe")
    work = ROOT / "release" / "work"
    out = ROOT / "release" / version
    for folder in (work, out):
        shutil.rmtree(folder, ignore_errors=True)
        folder.mkdir(parents=True)

    # Firmware
    run(pio, "run", "-e", "esp32-4848s040")
    image = (FIRMWARE / "firmware.bin").read_bytes()
    if fw_version.encode() + b"\0" not in image:
        sys.exit("firmware.bin ne contient pas la version attendue")
    if len(image) > APP_PARTITION:
        sys.exit("firmware trop gros pour sa partition")
    name = f"esp32-deck-firmware-{fw_version}"
    (out / f"{name}.bin").write_bytes(image)
    full = (FIRMWARE / "firmware.factory.bin").read_bytes()
    manifest = {"version": fw_version, "board": "4848S040", "proto": fw_proto, "file": f"{name}.bin",
                "size": len(image), "sha256": hashlib.sha256(image).hexdigest(),
                "full": {"file": f"{name}-complet.bin", "size": len(full), "sha256": hashlib.sha256(full).hexdigest()}}
    (out / f"{name}-complet.bin").write_bytes(full)
    (out / "firmware.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")

    # Logiciel
    run(dotnet, "test", "--artifacts-path", work / "tests", "--nologo", "-v", "quiet", cwd=PC)
    run(dotnet, "publish", APP, "-c", "Release", "-r", "win-x64", "--self-contained",
        "-p:DebugType=none", "-o", work / "app", "--artifacts-path", work / "build", "--nologo", "-v", "quiet", cwd=PC)
    (work / "notes.md").write_text(notes, encoding="utf-8")
    run(dotnet, "tool", "restore", cwd=PC)
    run(dotnet, "vpk", "pack", "--runtime", "win-x64", "--packId", "EspDeck", "--packVersion", version, "--packDir", work / "app",
        "--mainExe", "EspDeck.exe", "--packTitle", "ESP32 Deck", "--packAuthors", "SOSMika",
        "--icon", APP / "Assets" / "icon.ico", "--shortcuts", "StartMenuRoot", "--noPortable",
        "--releaseNotes", work / "notes.md", "--outputDir", out, cwd=PC)

    print(f"\nLogiciel {version}, firmware {fw_version} : {out}")
    for file in sorted(out.iterdir()):
        print(f"  {file.stat().st_size / 1e6:8.2f} Mo  {file.name}")


if __name__ == "__main__":
    main()
