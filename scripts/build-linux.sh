#!/usr/bin/env bash
# Builds the Linux packages of UPS Monitor (Ubuntu / Debian) into dist/linux:
#   upsmonitor_<version>_amd64.deb  – PCs and servers (64-bit Intel/AMD)
#   upsmonitor_<version>_arm64.deb  – Raspberry Pi 3/4/5/Zero 2 W with 64-bit OS, other ARM64
#   upsmonitor_<version>_armhf.deb  – Raspberry Pi with 32-bit OS
#   upsmonitor-<version>-linux-<arch>.tar.gz – the same program for distributions without dpkg
#                                              (Fedora, RHEL, openSUSE, Arch…), installed by instaleaza.sh
# Self-contained: .NET does not need to be installed on the target machine.
# Needs: .NET 10 SDK, dpkg-deb.   Usage: scripts/build-linux.sh [amd64 arm64 armhf]
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
version="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")"
out="$root/dist/linux"
archs=("$@"); [ ${#archs[@]} -eq 0 ] && archs=(amd64 arm64 armhf)

dotnet test "$root/tests/UpsMonitor.Core.Tests" -c Release --nologo -v q

rm -rf "$out"; mkdir -p "$out"
for arch in "${archs[@]}"; do
    case "$arch" in
        amd64) rid=linux-x64 ;;
        arm64) rid=linux-arm64 ;;
        armhf) rid=linux-arm ;;
        *) echo "arhitectură necunoscută: $arch" >&2; exit 1 ;;
    esac
    stage="$out/stage-$arch"
    app="$stage/opt/upsmonitor"
    dotnet publish "$root/src/UpsMonitor.Cli/UpsMonitor.Cli.csproj" -c Release -r "$rid" --self-contained true \
        -p:PublishSingleFile=true -p:DebugType=none -p:GenerateDocumentationFile=false -o "$app" --nologo -v q
    mkdir -p "$stage/usr/bin" "$stage/lib/systemd/system" "$stage/usr/share/doc/upsmonitor" "$stage/DEBIAN"
    ln -sf /opt/upsmonitor/upsmonitor "$stage/usr/bin/upsmonitor"
    install -m 644 "$root/packaging/linux/upsmonitor.service" "$stage/lib/systemd/system/upsmonitor.service"
    install -m 644 "$root/docs/LINUX.md" "$stage/usr/share/doc/upsmonitor/LINUX.md"
    # Window: applications-menu entry "UPS Monitor" (runs "upsmonitor gui") + icon
    install -D -m 644 "$root/packaging/linux/upsmonitor.desktop" "$stage/usr/share/applications/upsmonitor.desktop"
    install -D -m 644 "$root/packaging/linux/upsmonitor.png" "$stage/usr/share/icons/hicolor/256x256/apps/upsmonitor.png"
    install -D -m 644 "$root/packaging/linux/upsmonitor.png" "$stage/usr/share/pixmaps/upsmonitor.png"
    for f in postinst prerm postrm; do install -m 755 "$root/packaging/linux/debian/$f" "$stage/DEBIAN/$f"; done
    size="$(du -sk --exclude=DEBIAN "$stage" | cut -f1)"
    sed -e "s/@VERSION@/$version/" -e "s/@ARCH@/$arch/" -e "s/@SIZE@/$size/" \
        "$root/packaging/linux/debian/control" > "$stage/DEBIAN/control"
    chmod 755 "$app/upsmonitor"
    dpkg-deb --root-owner-group --build "$stage" "$out/upsmonitor_${version}_${arch}.deb" >/dev/null
    # Generic archive: program + systemd unit + guide, for any Linux with glibc and systemd
    gen="$out/gen-$arch/upsmonitor"
    mkdir -p "$gen"
    cp -a "$app/." "$gen/"
    install -m 644 "$root/packaging/linux/upsmonitor.service" "$gen/upsmonitor.service"
    install -m 644 "$root/docs/LINUX.md" "$gen/LINUX.md"
    install -m 644 "$root/packaging/linux/upsmonitor.desktop" "$gen/upsmonitor.desktop"
    install -m 644 "$root/packaging/linux/upsmonitor.png" "$gen/upsmonitor.png"
    tar -C "$out/gen-$arch" --owner=0 --group=0 -czf "$out/upsmonitor-${version}-linux-${arch}.tar.gz" upsmonitor
    rm -rf "$out/gen-$arch"
    rm -rf "$stage"
    echo "gata: $out/upsmonitor_${version}_${arch}.deb + upsmonitor-${version}-linux-${arch}.tar.gz"
done
