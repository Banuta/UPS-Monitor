# UPS Monitor 1.0.0 – document pentru verificare

Aplicație Windows (10/11 x64) care înlocuiește programul vechi PowerManager II: recunoaște automat UPS-urile
conectate prin USB, afișează starea lor și oprește calculatorul în siguranță la căderea curentului.

## 1. Ce se livrează

| Fișier | Ce este |
|---|---|
| `dist\UpsMonitor-Instalare-1.0.0.exe` | programul de instalare (asistent în română) – singurul fișier de trimis |
| sursele (`src\`, `tests\`, `installer\`, `scripts\`, `docs\`) | pentru verificarea codului |

Construire de la zero: `.\scripts\build-installer.ps1` (rulează testele, publică aplicația autonomă, face
programul de instalare). Necesită .NET 10 SDK și Inno Setup 6.

## 2. Ce instalează

- `C:\Program Files\UPS Monitor` – aplicația (autonomă, include .NET; nu cere nimic instalat în plus);
- serviciul Windows **UPS Monitor** (`UpsMonitor`, LocalSystem, pornire automată, repornire la eroare) – citește
  UPS-urile și decide oprirea PC-ului;
- iconița de lângă ceas (`UpsMonitor.exe --minimized`) la deschiderea sesiunii, pentru toți utilizatorii;
- scurtături în meniul Start (program, documentație, date și jurnale, dezinstalare), opțional pe desktop;
- intrare în **Setări → Aplicații** pentru dezinstalare (întreabă dacă șterge și setările/jurnalele).

**Nu instalează drivere** și nu modifică setări de securitate Windows. UPS-urile sunt citite prin driverul HID
inclus în Windows. Dacă găsește activ programul producătorului upsSmartView (serviciul `upsSmartServer`), propune
dezactivarea lui – doar cu acordul utilizatorului.

## 3. Date și confidențialitate

- Nicio conexiune de rețea (fără telemetrie, fără actualizări automate). Singura comunicare între procese este
  un canal local Windows (*named pipe* `UpsMonitor.v1`) între serviciu și iconița de lângă ceas.
- Se salvează doar local, în `C:\ProgramData\UpsMonitor`: setări, evenimentele UPS, o citire pe minut
  (tensiuni, baterie, temperatură) și, pentru dispozitive USB nerecunoscute, un raport tehnic al dispozitivului.
- Nu se colectează nimic despre utilizatori, clienți, fișiere sau programele de pe calculator.

## 4. Oprirea calculatorului (setări implicite)

Calculatorul se oprește la prima dintre: UPS-ul semnalează „baterie descărcată”; bateria sub 30 %; 5 minute
pe baterie. Înainte: fereastră de avertizare 60 s cu buton „Anulează oprirea PC-ului”; dacă revine curentul,
oprirea se anulează singură. Se declanșează doar pe date proaspete de la un UPS conectat (date vechi sau UPS care
nu mai răspunde nu opresc PC-ul). Mod de test: `"dryRun": true` în `settings.json` (oprirea doar se notează).

## 5. Comenzi către UPS

Doar comenzi verificate pe UPS-ul real, fiecare cu fereastră de confirmare (implicit „Nu”) și trecută în jurnal:
avertizor sonor pornit/oprit, test baterie 10 s, întreținere baterie, anulare. Oprirea/pornirea ieșirii UPS-ului
**nu** este oferită.

## 6. Ce a fost verificat pe hardware real

| Verificare | Rezultat |
|---|---|
| UPS Richcomm USB (`0665:5161`, `0925:1234`) – citire, în priză ↔ pe baterie, baterie descărcată | confirmat |
| UPS cu interfață MEC0003 (`0001:0000`) – citire continuă, date proaspete | confirmat (20/20 citiri noi în 2 min) |
| Procent baterie raportat de UPS (MEC0003), tensiune pe celulă → acumulator 24 V | confirmat |
| Comenzi avertizor / test 10 s / întreținere / anulare (MEC0003) | confirmat (efect observat pe UPS) |
| Detectare la conectare/deconectare USB, reconectare automată | confirmat |
| Decizia de oprire (baterie sub 30 % la UPS Richcomm, 26.11.2026 10:06) | confirmat în mod de test |
| Instalare cu asistentul pe PC-ul de dezvoltare: serviciu, iconiță, scurtături, Setări → Aplicații | confirmat |

Teste automate: 131 (protocol, parsare, profiluri, decizia de oprire, comenzi), toate trec; compilare fără
avertismente.

## 7. Ce NU a fost verificat (limitări cunoscute)

- **UPS-uri HID Power Device** (APC, Eaton etc.): driver implementat după specificație, fără UPS fizic de test.
- **Ocolirea (bypass)**: afișarea există (bitul 5 al stării la UPS-urile online), dar UPS-ul testat nu a raportat
  ocolirea când a fost activată din butoane.
- **Sarcina** la MEC0003: 0 % cu un încărcător mic; neverificat cu o sarcină mare.
- **Oprirea reală a PC-ului** a fost verificată doar în mod de test (decizia), nu cu oprire efectivă.
- **Programul de instalare**: dezinstalarea și preluarea setărilor de la o rulare anterioară fără instalare nu au
  fost încercate.
- Celelalte ~30 de modele ale firmei: se identifică automat; cele nerecunoscute produc raport de diagnostic
  (`docs\ADAUGARE_MODELE.md`).
- Executabilele nu sunt semnate digital (Windows SmartScreen afișează un avertisment la instalare).
- Orice utilizator autentificat pe PC poate trimite din fereastră comenzile de mai sus (cu confirmare).

## 8. Pași de test propuși

1. Instalează `UpsMonitor-Instalare-1.0.0.exe`; verifică: serviciul „UPS Monitor” rulează (services.msc),
   iconița apare lângă ceas, scurtăturile din meniul Start.
2. Conectează un UPS prin USB: apare în listă în câteva secunde; datele se schimbă (fila „Date în timp real”).
3. Scoate UPS-ul din priză: starea devine „PE BATERIE”, apare notificare; bagă-l la loc: „Curent revenit”.
4. Lasă-l pe baterie 5 minute (sau până sub 30 %): apare avertizarea de oprire; verifică butonul „Anulează”.
   (Pentru o probă fără oprire, pune `"dryRun": true` și repornește serviciul.)
5. Fila „Comenzi”: avertizorul sonor (starea afișată se schimbă), test 10 s (UPS-ul trece pe baterie și revine).
6. Deconectează cablul USB: UPS-ul apare „deconectat”; la reconectare revine singur.
7. Dezinstalează din Setări → Aplicații: serviciul și fișierele dispar; datele rămân doar dacă alegi „Nu”.
