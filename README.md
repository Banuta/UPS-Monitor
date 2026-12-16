# UPS Monitor

Aplicație pentru monitorizarea UPS-urilor conectate prin USB, pe **Windows 11 (x64)** și **Linux (Ubuntu, Debian,
inclusiv Raspberry Pi)**. Înlocuiește PowerManager II (Richcomm). Pentru Linux vezi [docs/LINUX.md](docs/LINUX.md).

- scanează UPS-urile la pornire și **detectează instant** conectarea/deconectarea USB (notificări Plug and Play);
- identifică automat modelul/protocolul, **doar cu interogări de citire**; mai multe UPS-uri simultan;
- afișează doar valorile pe care UPS-ul le furnizează efectiv – restul apar „indisponibilă”;
- listează dispozitivele nerecunoscute și salvează un **raport de diagnostic** pentru adăugarea suportului;
- oprește PC-ul în siguranță la căderea curentului (avertizare + anulare; mod test disponibil);
- **nu instalează drivere**: folosește driverul HID inclus în Windows.

## Structura

| Proiect | Rol |
|---|---|
| `src/UpsMonitor.Core` | (Windows + Linux) USB HID – Windows prin hid.dll, Linux prin hidraw/usbfs (`Hid/Linux`) –, transporturi (Richcomm UART, descriptori text), protocoale (Megatec, HID Power Device), detectare automată, profiluri, motor, jurnal, politica de oprire |
| `src/UpsMonitor.Service` | serviciul Windows `UpsMonitor` (rulează fără utilizator logat, servește interfața prin named pipe) |
| `src/UpsMonitor.Tray` | iconița din bara de sistem + fereastra cu UPS-urile; fără serviciu rulează singură („mod local”) |
| `src/UpsMonitor.Cli` | `upsmon` (Windows) / `upsmonitor` (Linux) – stare, comenzi, scanare, detectare, rapoarte de diagnostic; pe Linux și serviciul (`upsmonitor daemon`), care servește și fereastra (`upsmonitor gui`, pagina locală http://127.0.0.1:8484, `Web/`) |
| `packaging/linux` | serviciul systemd și fișierele pachetului `.deb` |
| `tests/UpsMonitor.Core.Tests` | 144 de teste automate (rulează pe Windows și pe Linux) |
| `docs/` | protocoale, inventarul pachetului original, modele confirmate, adăugarea modelelor |
| `prototype-python/` | prototipul și uneltele de investigare folosite la descifrarea protocoalelor |

## Compilare

Necesită .NET 10 SDK (`winget install Microsoft.DotNet.SDK.10`).

```powershell
dotnet build UpsMonitor.sln
dotnet test tests\UpsMonitor.Core.Tests
.\scripts\publish.ps1          # pachet autonom win-x64 în .\dist (nu cere .NET pe PC-ul țintă)
.\scripts\build-installer.ps1  # teste + publicare + program de instalare: dist\UpsMonitor-Instalare-<versiune>.exe
```

Pachetele Linux (`.deb` amd64 / arm64 / armhf, autonome) se construiesc pe Linux cu `scripts/build-linux.sh`,
în `dist/linux/`.

Programul de instalare se construiește cu Inno Setup 6 (`winget install JRSoftware.InnoSetup`); textele lui în
română sunt în `installer\Romanian.isl`, iar scriptul în `installer\UpsMonitor.iss`. Versiunea se schimbă în
`Directory.Build.props`. Pictograma se regenerează cu `scripts\make-icon.ps1`.

## Instalare pe un PC (Windows 10/11 x64)

1. Copiază `UpsMonitor-Instalare-<versiune>.exe` pe PC și rulează-l (cere drepturi de administrator).
2. Asistentul în română instalează:
   - aplicația în `C:\Program Files\UPS Monitor` (autonomă, nu cere .NET instalat; **niciun driver**: UPS-urile
     se citesc prin driverul HID inclus în Windows);
   - serviciul Windows **UPS Monitor** (pornire automată, repornire la eroare), care citește UPS-urile și
     oprește PC-ul în siguranță;
   - iconița de lângă ceas la deschiderea sesiunii (opțiune bifată implicit), scurtături în meniul Start
     (program, documentație, folderul cu date) și, opțional, pe desktop.
   Dacă pe PC rulează programul producătorului upsSmartView, asistentul propune dezactivarea serviciului lui
   (două programe care citesc același UPS primesc date greșite).
3. Dezinstalare: **Setări → Aplicații → UPS Monitor** sau din meniul Start. La final întreabă dacă șterge și
   setările/jurnalele.

Variantă fără asistent (scripturi): copiază folderul `dist`, apoi în PowerShell ca Administrator
`Set-ExecutionPolicy -Scope Process Bypass; .\install.ps1` (dezinstalare `.\uninstall.ps1`).

Setări: `%ProgramData%\UpsMonitor\settings.json` (se creează la prima pornire). Implicit: oprirea PC-ului după
   5 min pe baterie, sub 30 % sau la semnalul „baterie descărcată”, cu 60 s de avertizare. Pentru probe pune
   `"dryRun": true` (oprirea doar se simulează) și repornește serviciul.

Fără instalare (probă rapidă): rulează `dist\app\UpsMonitor.exe` – merge în „mod local”, cu datele în
`%LocalAppData%\UpsMonitor`.

> Executabilele nu sunt semnate digital: Windows SmartScreen poate afișa un avertisment până la semnarea cu un
> certificat de semnare a codului al firmei.

## Utilizare

- **Fereastra** (identitate TED Electric: sigla sus, culorile firmei, jos linkul www.tedelectric.eu): în stânga lista UPS-urilor (culoarea stării și procentul bateriei) și jurnalul de evenimente; în
  dreapta, pentru UPS-ul ales, patru file:
  - *Prezentare generală* – indicator baterie, schema fluxului de energie (rețea → redresor → invertor →
    consumatori, ocolire/bypass, baterie), alarme, valori;
  - *Date în timp real* – grafice pentru ultimele 15 minute;
  - *Comenzi* – doar comenzile verificate pe acel tip de UPS (avertizor sonor, test 10 s, întreținere baterie,
    anulare), fiecare cu confirmare și trecută în jurnal;
  - *Detalii tehnice* – regim de funcționare și biți de stare, celule, valori nominale, firmware, amprentă.
  Dispozitivele în curs de identificare sau nerecunoscute apar tot în listă, cu buton pentru raportul de diagnostic.
  Închiderea ferestrei o ascunde lângă ceas (monitorizarea continuă); ieșire: clic dreapta pe iconiță → Ieșire.
- **Jurnal**: `…\UpsMonitor\logs\events.jsonl`, istoric `history-AAAA-LL.csv`, rapoarte `logs\diagnostics\*.json`.
- **Consolă**:

  ```powershell
  upsmon scan --probe     # UPS-urile conectate și valorile lor
  upsmon detect           # identificare automată pe fiecare candidat
  upsmon report C:\diag   # rapoarte de diagnostic JSON
  upsmon watch 120        # citește UPS-urile 120 s și arată câte citiri au valori noi
  ```

  (`upsmon watch` deschide UPS-ul direct: oprește întâi serviciul, altfel două programe îl citesc simultan.)

Model nou / nerecunoscut: vezi [docs/ADAUGARE_MODELE.md](docs/ADAUGARE_MODELE.md).
Ce e confirmat pe hardware: [docs/MODELE_CONFIRMATE.md](docs/MODELE_CONFIRMATE.md).
