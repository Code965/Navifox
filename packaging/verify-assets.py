"""Controlla i canali e i pacchetti prima di rendere pubblica una release."""
import hashlib
import json
import pathlib
import sys

folder = pathlib.Path(sys.argv[1])
version = sys.argv[2]
for channel in ("win", "linux"):
    manifest = json.loads((folder / f"releases.{channel}.json").read_text(encoding="utf-8-sig"))
    packages = [item for item in manifest["Assets"] if item["Version"] == version]
    assert any(item["Type"] == "Full" for item in packages), f"Pacchetto completo mancante: {channel}"
    for package in packages:
        path = folder / package["FileName"]
        assert path.is_file() and path.stat().st_size == package["Size"], path
        assert hashlib.sha256(path.read_bytes()).hexdigest().lower() == package["SHA256"].lower(), path
assert (folder / "Navifox-win-Setup.exe").is_file()
assert (folder / f"Navifox-{version}-linux-x64.deb").is_file()
assert any(folder.glob("*.AppImage")), "AppImage mancante"
hashes = []
for path in sorted(folder.iterdir()):
    if path.is_file() and path.name != "SHA256SUMS":
        hashes.append(f"{hashlib.sha256(path.read_bytes()).hexdigest()}  {path.name}")
(folder / "SHA256SUMS").write_text("\n".join(hashes) + "\n", encoding="utf-8")
print(f"Verificati Windows, Linux, .deb e AppImage per {version}")
