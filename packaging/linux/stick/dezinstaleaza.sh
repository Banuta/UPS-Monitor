#!/usr/bin/env bash
# UPS Monitor – dezinstalare.  Rulare: sudo bash dezinstaleaza.sh   (--tot șterge și setările și jurnalul)
set -u
if [ "$(id -u)" -ne 0 ]; then exec sudo bash "${BASH_SOURCE[0]}" "$@"; fi
all=0; for a in "$@"; do [ "$a" = "--tot" ] && all=1; done

if command -v dpkg >/dev/null 2>&1 && dpkg -s upsmonitor >/dev/null 2>&1; then
    if [ "$all" = 1 ]; then dpkg --purge upsmonitor; else dpkg --remove upsmonitor; fi
else
    if command -v systemctl >/dev/null 2>&1; then
        systemctl disable --now upsmonitor >/dev/null 2>&1 || true
        rm -f /etc/systemd/system/upsmonitor.service
        systemctl daemon-reload >/dev/null 2>&1 || true
    fi
    pkill -f '/opt/upsmonitor/upsmonitor daemon' >/dev/null 2>&1 || true
    rm -rf /opt/upsmonitor
    rm -f /usr/share/applications/upsmonitor.desktop /usr/share/icons/hicolor/256x256/apps/upsmonitor.png
    [ "$(readlink /usr/local/bin/upsmonitor 2>/dev/null)" = /opt/upsmonitor/upsmonitor ] && rm -f /usr/local/bin/upsmonitor
    [ "$(readlink /usr/bin/upsmonitor 2>/dev/null)" = /opt/upsmonitor/upsmonitor ] && rm -f /usr/bin/upsmonitor
    [ "$all" = 1 ] && rm -rf /var/lib/upsmonitor
fi
echo "UPS Monitor a fost dezinstalat.$([ "$all" = 1 ] || echo ' Setările au rămas în /var/lib/upsmonitor (ștergere: --tot).')"
