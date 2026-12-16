#!/usr/bin/env bash
# UPS Monitor (TED Electric) – instalare pe orice Linux, de pe stick.
# Rulare:  sudo bash instaleaza.sh
# Recunoaște singur procesorul (PC obișnuit / Raspberry Pi) și tipul de Linux:
#   Ubuntu, Debian, Mint, Raspberry Pi OS… → pachetul .deb
#   Fedora, RHEL, Rocky, Alma, CentOS, openSUSE, Arch, Manjaro… → arhiva generică
# Opțiuni: --generic (forțează arhiva generică), --da (răspunde „da” la întrebări), --fara-fereastra
set -u

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
yes=0; force_generic=0; open_window=1; session=""
for a in "$@"; do
    case "$a" in
        --da|--yes|-y) yes=1 ;;
        --generic) force_generic=1 ;;
        --fara-fereastra) open_window=0 ;;
        --sesiune=*) session="${a#--sesiune=}" ;;
    esac
done

say()  { printf '%s\n' "$*"; }
ok()   { printf '  \033[32m✓\033[0m %s\n' "$*"; }
warn() { printf '  \033[33m!\033[0m %s\n' "$*"; }
fail() { printf '\n\033[31mEROARE:\033[0m %s\n' "$*"; exit 1; }
ask()  { [ "$yes" = 1 ] && return 0; local r; read -r -p "  $1 (da/nu): " r; case "${r,,}" in d|da|y|yes) return 0 ;; *) return 1 ;; esac; }

say ""
say "=== UPS Monitor – instalare Linux (TED Electric, www.tedelectric.eu) ==="
say ""

# 1. Administrator
if [ "$(id -u)" -ne 0 ]; then
    if command -v sudo >/dev/null 2>&1; then
        say "Este nevoie de drepturi de administrator – introduceți parola utilizatorului:"
        # sudo clears the desktop variables: they are passed on so the window can open at the end for this user.
        exec sudo bash "${BASH_SOURCE[0]}" "$@" "--sesiune=$(id -u)|${DISPLAY:-}|${WAYLAND_DISPLAY:-}|${XDG_RUNTIME_DIR:-}"
    fi
    fail "Rulați ca administrator:  su -c 'bash $here/instaleaza.sh'"
fi

# 2. Procesor
case "$(uname -m)" in
    x86_64|amd64)  deb_arch=amd64; gen_arch=amd64; cpu="PC 64 biți (Intel/AMD)" ;;
    aarch64|arm64) deb_arch=arm64; gen_arch=arm64; cpu="ARM 64 biți (ex. Raspberry Pi cu sistem pe 64 de biți)" ;;
    armv7l|armv8l) deb_arch=armhf; gen_arch=armhf; cpu="ARM 32 biți (ex. Raspberry Pi cu sistem pe 32 de biți)" ;;
    armv6l)        fail "Procesor ARMv6 (Raspberry Pi 1 / Zero prima versiune): nu este suportat. Folosiți un Raspberry Pi 2 sau mai nou." ;;
    i?86)          fail "Sistem pe 32 de biți Intel: nu este suportat. Instalați un Linux pe 64 de biți." ;;
    *)             fail "Procesor necunoscut: $(uname -m)" ;;
esac
ok "Procesor: $cpu"

# 3. Tipul de Linux
distro="Linux"
if [ -r /etc/os-release ]; then
    # shellcheck disable=SC1091
    distro="$(. /etc/os-release; echo "${PRETTY_NAME:-$NAME}")"
fi
ok "Sistem: $distro"
if ldd --version 2>&1 | grep -qi musl; then
    fail "Sistemul folosește musl (de ex. Alpine Linux): nu este suportat. Folosiți Ubuntu, Debian, Fedora, openSUSE sau Arch."
fi
has_systemd=0; [ -d /run/systemd/system ] && has_systemd=1
[ "$has_systemd" = 1 ] && ok "Pornire automată: systemd" || warn "systemd nu rulează: serviciul nu va porni automat (vezi la final)"

version="$(ls "$here"/pachete/upsmonitor_*_"$deb_arch".deb 2>/dev/null | sed -n 's/.*upsmonitor_\(.*\)_'"$deb_arch"'\.deb/\1/p' | sort -V | tail -1)"
[ -n "$version" ] || version="$(ls "$here"/pachete/upsmonitor-*-linux-"$gen_arch".tar.gz 2>/dev/null | sed -n 's/.*upsmonitor-\(.*\)-linux-.*/\1/p' | sort -V | tail -1)"
[ -n "$version" ] || fail "Nu găsesc pachetele în $here/pachete (copiați tot folderul de pe stick)."
deb="$here/pachete/upsmonitor_${version}_${deb_arch}.deb"
tgz="$here/pachete/upsmonitor-${version}-linux-${gen_arch}.tar.gz"
ok "Versiune: UPS Monitor $version"
say ""

# 4. NUT ocupă UPS-ul: îl oprim (cu acordul utilizatorului)
nut_running=""
for p in usbhid-ups blazer_usb nutdrv_qx richcomm_usb upsdrvctl upsd apcupsd; do
    pgrep -x "$p" >/dev/null 2>&1 && nut_running="$nut_running $p"
done
if [ -n "$nut_running" ]; then
    warn "Rulează alt program de UPS (${nut_running# }), care blochează UPS-ul."
    if ask "Îl opresc și îl dezactivez (recomandat)?"; then
        if [ "$has_systemd" = 1 ]; then
            for u in nut-monitor nut-server nut-driver.target nut-driver-enumerator.service nut-driver-enumerator.path nut.target apcupsd; do
                systemctl disable --now "$u" >/dev/null 2>&1 || true
            done
        fi
        upsdrvctl stop >/dev/null 2>&1 || true
        for p in $nut_running; do pkill -x "$p" >/dev/null 2>&1 || true; done
        sleep 1
        ok "Programul vechi de UPS a fost oprit și nu mai pornește automat"
    else
        warn "Rămâne pornit: UPS Monitor poate să nu vadă UPS-ul."
    fi
    say ""
fi

# 5. Instalare
if [ "$force_generic" = 0 ] && command -v dpkg >/dev/null 2>&1 && [ -f "$deb" ]; then
    say "Instalez pachetul $(basename "$deb")…"
    # dpkg -i lucrează fără internet; dependențele (libc, libstdc++) există pe orice sistem Debian/Ubuntu
    if ! dpkg -i "$deb"; then
        warn "Lipsesc componente de sistem – încerc să le instalez cu apt (necesită internet)…"
        apt-get install -f -y || fail "Instalarea a eșuat. Trimiteți mesajele de mai sus la TED Electric."
    fi
    ok "Pachet instalat"
else
    [ -f "$tgz" ] || fail "Lipsește arhiva $(basename "$tgz") de pe stick."
    say "Instalez arhiva $(basename "$tgz") (Linux fără dpkg)…"
    command -v systemctl >/dev/null 2>&1 && systemctl stop upsmonitor >/dev/null 2>&1 || true
    rm -rf /opt/upsmonitor
    mkdir -p /opt
    tar -xzf "$tgz" -C /opt || fail "Arhiva nu s-a putut dezarhiva."
    chmod 755 /opt/upsmonitor/upsmonitor
    ln -sf /opt/upsmonitor/upsmonitor /usr/local/bin/upsmonitor
    [ -e /usr/bin/upsmonitor ] || ln -sf /opt/upsmonitor/upsmonitor /usr/bin/upsmonitor
    mkdir -p /var/lib/upsmonitor
    if [ "$has_systemd" = 1 ]; then
        sed 's#/usr/bin/upsmonitor#/opt/upsmonitor/upsmonitor#' /opt/upsmonitor/upsmonitor.service > /etc/systemd/system/upsmonitor.service
        command -v restorecon >/dev/null 2>&1 && restorecon -R /opt/upsmonitor /etc/systemd/system/upsmonitor.service >/dev/null 2>&1 || true
        systemctl daemon-reload
        systemctl enable upsmonitor >/dev/null 2>&1 || true
        systemctl restart upsmonitor || warn "Serviciul nu a pornit: journalctl -u upsmonitor"
    fi
    # Window: applications-menu entry "UPS Monitor"
    if [ -f /opt/upsmonitor/upsmonitor.desktop ]; then
        mkdir -p /usr/share/applications /usr/share/icons/hicolor/256x256/apps
        sed 's#^Exec=upsmonitor#Exec=/opt/upsmonitor/upsmonitor#' /opt/upsmonitor/upsmonitor.desktop > /usr/share/applications/upsmonitor.desktop
        install -m 644 /opt/upsmonitor/upsmonitor.png /usr/share/icons/hicolor/256x256/apps/upsmonitor.png
        command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database -q /usr/share/applications || true
        command -v gtk-update-icon-cache >/dev/null 2>&1 && gtk-update-icon-cache -q -t /usr/share/icons/hicolor || true
    fi
    ok "Program instalat în /opt/upsmonitor"
fi

/opt/upsmonitor/upsmonitor --version >/dev/null 2>&1 || fail "Programul nu pornește pe acest sistem. Rulați: /opt/upsmonitor/upsmonitor --version și trimiteți mesajul la TED Electric."

# 6. Rezultat
say ""
if [ "$has_systemd" = 1 ]; then
    if systemctl is-active --quiet upsmonitor; then
        ok "Serviciul UPS Monitor rulează și pornește automat la fiecare pornire a PC-ului"
    else
        warn "Serviciul nu rulează. Detalii: journalctl -u upsmonitor -n 50"
    fi
    say ""
    say "Citesc UPS-ul (câteva secunde)…"
    sleep 6
    say ""
    upsmonitor status || true
    # Opens the window on the desktop of the user who started the installer (not as root).
    if [ "$open_window" = 1 ] && systemctl is-active --quiet upsmonitor; then
        IFS='|' read -r s_uid s_display s_wayland s_runtime <<< "$session"
        if [ -z "$session" ] && [ -n "${SUDO_UID:-}" ]; then s_uid="$SUDO_UID"; s_runtime="/run/user/$SUDO_UID"; s_display=":0"; fi
        if [ -n "${s_uid:-}" ] && [ "$s_uid" != 0 ] && { [ -n "${s_display:-}" ] || [ -n "${s_wayland:-}" ]; }; then
            say ""
            ok "Deschid fereastra UPS Monitor…"
            sudo -u "#$s_uid" env DISPLAY="$s_display" WAYLAND_DISPLAY="$s_wayland" XDG_RUNTIME_DIR="$s_runtime" \
                DBUS_SESSION_BUS_ADDRESS="unix:path=$s_runtime/bus" upsmonitor gui >/dev/null 2>&1 &
        fi
    fi
else
    warn "Porniți monitorizarea manual (de ex. din /etc/rc.local):  /opt/upsmonitor/upsmonitor daemon &"
fi

say ""
say "=== Gata ==="
say "  Fereastra UPS Monitor:        meniul de aplicații → „UPS Monitor” (sau comanda: upsmonitor gui)"
say "                                adresa în browser: http://127.0.0.1:8484"
say "  Starea UPS-ului în terminal:  upsmonitor status"
say "  Dacă UPS-ul nu apare:         sudo upsmonitor diag   (trimiteți fișierul creat la TED Electric)"
say "  Dezinstalare:                 sudo bash $here/dezinstaleaza.sh"
say ""
