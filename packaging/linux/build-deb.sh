#!/usr/bin/env bash
# Baut das .deb-Paket aus einer Veröffentlichung (dotnet publish -r linux-x64 --self-contained).
# Aufruf: packaging/linux/build-deb.sh <publish-ordner> <version> <ausgabe-ordner>
set -euo pipefail

publish="$1"; version="$2"; out="$3"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "invalid version '$version'" >&2; exit 1; }
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root="$(mktemp -d)"
trap 'rm -rf "$root"' EXIT

install -d "$root/DEBIAN" "$root/opt/hostdeck" "$root/usr/bin" "$root/usr/share/applications"
cp -a "$publish"/. "$root/opt/hostdeck/"
# Keine Schreibrechte für andere, ausführbar nur das Programm
find "$root/opt/hostdeck" -type d -exec chmod 755 {} +
find "$root/opt/hostdeck" -type f -exec chmod 644 {} +
chmod 755 "$root/opt/hostdeck/hostdeck"
find "$root/opt/hostdeck" -name '*.so' -exec chmod 644 {} +
ln -s /opt/hostdeck/hostdeck "$root/usr/bin/hostdeck"
install -m 644 "$here/hostdeck.desktop" "$root/usr/share/applications/hostdeck.desktop"
for size in 32 48 64 128 256; do
  install -d "$root/usr/share/icons/hicolor/${size}x${size}/apps"
  install -m 644 "$here/icons/hostdeck-$size.png" "$root/usr/share/icons/hicolor/${size}x${size}/apps/hostdeck.png"
done

# ICU hat je Distribution einen anderen Paketnamen (Ubuntu 22.04: libicu70, 24.04: libicu74, neuere: 76/77/78 …)
# – .NET lädt jede Version ab 50; neuere zuerst, damit apt die vorhandene wählt.
icu_deps=$(for v in $(seq 90 -1 70); do printf 'libicu%s | ' "$v"; done | sed 's/ | $//')

installed_kb=$(du -sk "$root/opt" "$root/usr" | awk '{s+=$1} END {print s}')
cat > "$root/DEBIAN/control" <<CONTROL
Package: hostdeck
Version: $version
Section: net
Priority: optional
Architecture: amd64
Maintainer: HostDeck <noreply@users.noreply.github.com>
Installed-Size: $installed_kb
Depends: libc6, libstdc++6, libssl3 | libssl3t64, $icu_deps, libfontconfig1, libx11-6, libice6, libsm6, zlib1g
Recommends: freerdp3-x11
Suggests: libsecret-1-0
Homepage: https://github.com/jc010220/HostDeck
Description: Connection manager for RDP, SSH, SFTP, Telnet, serial and VNC
 mRemoteNG-compatible connection manager with an encrypted database (SQLCipher,
 Argon2id), shared team libraries, quick search, split view, built-in terminal
 and SFTP browser. RDP sessions use FreeRDP 3 (package freerdp3-x11).
CONTROL
(cd "$root" && find opt usr -type f -exec md5sum {} + > DEBIAN/md5sums)

mkdir -p "$out"
dpkg-deb --root-owner-group --build "$root" "$out/hostdeck_${version}_amd64.deb"
echo "Built $out/hostdeck_${version}_amd64.deb"
