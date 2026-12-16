#!/usr/bin/env bash
# Builds the content of the Linux installation stick in dist/stick/UPS-Monitor-Linux (+ a .zip of it).
# Copy the folder UPS-Monitor-Linux to the root of a USB stick (FAT32/exFAT is fine).
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
version="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")"
"$root/scripts/build-linux.sh" amd64 arm64 armhf
stick="$root/dist/stick/UPS-Monitor-Linux"
rm -rf "$root/dist/stick"; mkdir -p "$stick/pachete"
cp "$root"/dist/linux/upsmonitor_"$version"_*.deb "$root"/dist/linux/upsmonitor-"$version"-linux-*.tar.gz "$stick/pachete/"
install -m 755 "$root/packaging/linux/stick/instaleaza.sh" "$root/packaging/linux/stick/dezinstaleaza.sh" "$stick/"
# Windows Notepad and Linux editors both read UTF-8 with CRLF
sed 's/$/\r/' "$root/packaging/linux/stick/CITESTE-MA.txt" > "$stick/CITESTE-MA.txt"
cp "$root/docs/LINUX.md" "$stick/LINUX.md"
(cd "$stick/pachete" && sha256sum * > SHA256SUMS.txt)
(cd "$root/dist/stick" && zip -qr "UPS-Monitor-Linux-$version.zip" UPS-Monitor-Linux)
echo "Stick: $stick"
echo "Arhivă: $root/dist/stick/UPS-Monitor-Linux-$version.zip"
