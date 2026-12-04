#!/usr/bin/env bash
set -euo pipefail

version="${1:?Indicare la versione}"
notes="${2:?Indicare il file delle note}"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]] || { echo 'Versione non valida' >&2; exit 1; }
root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
publish="$root/bin/linux-publish/$version"
output="$root/artifacts/linux-packages"
[[ ! -e "$publish" ]] || { echo "Cartella di compilazione già esistente: $publish" >&2; exit 1; }
mkdir -p "$root/bin" "$output"

dotnet publish "$root/App/Navifox.App.csproj" -c Release -r linux-x64 --self-contained true \
  -o "$publish" "-p:Version=$version" '-p:NavifoxUpdateSource=https://github.com/Code965/Navifox' --nologo -v:minimal

# Velopack mantiene un canale Linux separato da quello Windows.
vpk pack --packId Navifox --packVersion "$version" --packDir "$publish" --mainExe Navifox \
  --packTitle NaviFox --packAuthors NaviFox --icon "$publish/navifox.png" --runtime linux-x64 \
  --channel linux --categories 'Development;Database;' --releaseNotes "$notes" --outputDir "$output"

# Installazione nativa per Zorin OS, Ubuntu, Debian e Linux Mint.
stage="$(mktemp -d "$root/bin/linux-deb.XXXXXX")"
mkdir -p "$stage/DEBIAN" "$stage/opt/navifox" "$stage/usr/bin" \
  "$stage/usr/share/applications" "$stage/usr/share/icons/hicolor/512x512/apps" "$stage/usr/share/doc/navifox"
cp -a "$publish/." "$stage/opt/navifox/"
chmod 755 "$stage/opt/navifox/Navifox"
ln -s /opt/navifox/Navifox "$stage/usr/bin/navifox"
cp "$publish/navifox.png" "$stage/usr/share/icons/hicolor/512x512/apps/navifox.png"
cp "$root/packaging/linux/navifox.desktop" "$stage/usr/share/applications/navifox.desktop"
cp "$root/packaging/linux/LEGGIMI-LINUX.txt" "$stage/usr/share/doc/navifox/LEGGIMI-LINUX.txt"
cp "$root/LICENSE" "$stage/usr/share/doc/navifox/copyright"
deb_version="${version/-/\~}"
installed_size="$(du -sk "$stage/opt/navifox" | cut -f1)"
cat > "$stage/DEBIAN/control" <<EOF
Package: navifox
Version: $deb_version
Section: devel
Priority: optional
Architecture: amd64
Maintainer: NaviFox
Homepage: https://github.com/Code965/Navifox
Installed-Size: $installed_size
Depends: ca-certificates, libc6 (>= 2.35), libgcc-s1, libstdc++6, libgssapi-krb5-2, libicu70 | libicu74 | libicu76 | libicu77 | libicu78, libssl3 | libssl3t64, zlib1g, tzdata, libx11-6, libice6, libsm6, libfontconfig1, libfreetype6, libxcb1, libxcursor1, libxrandr2, libxi6, libgtk-3-0 | libgtk-3-0t64, libsecret-tools, xdg-utils
Recommends: gnome-keyring
Description: NaviFox Database Studio
 Client per MySQL, MariaDB, PostgreSQL, SQL Server e SQLite.
 Interfaccia desktop con editor SQL, griglia dati, trasferimenti e backup.
EOF
chmod -R u+rwX,go+rX "$stage"
desktop-file-validate "$stage/usr/share/applications/navifox.desktop"
dpkg-deb --root-owner-group --build "$stage" "$output/Navifox-$version-linux-x64.deb"
cp "$root/packaging/linux/LEGGIMI-LINUX.txt" "$output/LEGGIMI-LINUX.txt"

echo "Pacchetti Linux pronti in $output"
