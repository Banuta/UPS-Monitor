# UPS Monitor pe Linux (Ubuntu / Debian)

Același program ca pe Windows, cu aceleași drivere, profiluri de modele, reguli de oprire și jurnal.
Un singur program pentru toate tipurile de interfață USB:

| Interfață UPS | Exemplu | Cum comunică pe Linux |
|---|---|---|
| Richcomm (punte USB→serial, Megatec) | `0925:1234`, `0665:5161` | `/dev/hidrawN` (rapoarte HID) |
| MEC0003 și similare (Megatec prin texte USB) | `0001:0000` | `/dev/bus/usb/…` (cereri GET_DESCRIPTOR, limba 0x0409 / 0x0408 exact ca programul producătorului) |
| HID Power Device standard | APC, Eaton, CyberPower… | `/dev/hidrawN` (descriptorul HID citit din sysfs) |

Nu instalează drivere și nu folosește NUT, libusb sau hidapi: doar interfețele standard ale kernelului.

## Instalare

Alegeți pachetul după procesor (`dpkg --print-architecture`):

- `upsmonitor_<versiune>_amd64.deb`: PC-uri și servere obișnuite
- `upsmonitor_<versiune>_arm64.deb`: Raspberry Pi cu sistem pe 64 de biți
- `upsmonitor_<versiune>_armhf.deb`: Raspberry Pi cu sistem pe 32 de biți

```
sudo apt install ./upsmonitor_1.1.1_amd64.deb
```

Serviciul `upsmonitor` pornește singur și repornește automat la fiecare pornire a PC-ului.
Nu trebuie instalat .NET: pachetul conține tot.

## Utilizare

**Fereastra UPS Monitor**: meniul de aplicații → „UPS Monitor” (categoria Sistem), sau comanda `upsmonitor gui`.
Are aceleași informații ca fereastra de pe Windows: UPS-urile conectate, acumulatorul, fluxul de energie, alarmele,
graficele din ultimele 16 minute, comenzile către UPS, detaliile tehnice și jurnalul de evenimente.
Fereastra este o pagină servită de serviciul UPS Monitor numai pentru acest calculator, la adresa
http://127.0.0.1:8484 (se poate deschide în orice browser de pe acest PC; din rețea nu este accesibilă).
Portul se poate schimba cu variabila `UPSMONITOR_PORT` în serviciu (`sudo systemctl edit upsmonitor`).

```
upsmonitor gui               # deschide fereastra
upsmonitor status            # starea UPS-urilor (merge și fără sudo)
upsmonitor status --watch    # actualizare continuă, la 3 secunde
upsmonitor command test      # comandă către UPS (cere confirmare): beeper | test | intretinere | anulare
upsmonitor cancel-shutdown   # anulează oprirea programată a PC-ului
sudo upsmonitor diag         # diagnostic complet, într-o arhivă .tar.gz de trimis la service
journalctl -u upsmonitor -f  # jurnalul serviciului
```

## Dacă UPS-ul nu apare

1. Rulați `sudo upsmonitor diag` și trimiteți arhiva `.tar.gz` creată.
2. Cea mai frecventă cauză este **NUT** (Network UPS Tools): ocupă interfața USB a UPS-ului.
   Opriți-l: `sudo systemctl disable --now nut-server nut-monitor nut-driver.target`,
   apoi `sudo systemctl restart upsmonitor`.
   Interfețele MEC0003 funcționează chiar și când NUT ocupă interfața, dar două programe care interoghează
   același UPS se încurcă reciproc: păstrați doar unul.
3. Comenzile `scan`, `detect`, `watch`, `report` vorbesc direct cu UPS-ul. Ele refuză să ruleze cât timp
   serviciul este pornit. Pentru ele: `sudo systemctl stop upsmonitor`, apoi `sudo upsmonitor scan --probe`.

## Setări

Fișierul `/var/lib/upsmonitor/settings.json` are aceleași opțiuni ca pe Windows.
Implicit: oprirea PC-ului după 5 minute pe baterie sau sub 30% baterie, cu avertisment de 60 s
trimis tuturor terminalelor (`wall`). Oprirea se face prin `systemctl poweroff`.
Pentru o probă fără oprire reală, setați `"dryRun": true` în secțiunea `shutdown`, apoi
`sudo systemctl restart upsmonitor`.

Jurnalul de evenimente: `/var/lib/upsmonitor/logs/`.

## Dezinstalare

```
sudo apt remove upsmonitor        # păstrează setările
sudo apt purge upsmonitor         # șterge și setările și jurnalul
```

## Construire pachete (pentru dezvoltare)

Pe orice Linux cu .NET 10 SDK și `dpkg-deb`: `scripts/build-linux.sh` creează pachetele în `dist/linux/`.
