# Modele și drivere – ce este confirmat și ce nu

Legendă: **Confirmat** = testat pe hardware real în această sesiune (dovada indicată). **Neconfirmat** = implementat după
documentație publică/analiză, fără test pe un UPS fizic.

## Interfețe/protocoale

| Driver aplicație | Interfață | Stare | Dovezi |
|---|---|---|---|
| `megatec-richcomm-hid` | Richcomm USB→UART, `0665:5161` | **Confirmat** | 15/15 răspunsuri `Q1` în 0,25 s, `F` = `#220.0 003 12.00 50.0`; trecere în priză ↔ pe baterie observată (jurnal 10:09–10:12, 10:51). |
| `megatec-richcomm-hid` | Richcomm USB→UART, `0925:1234` | **Parțial confirmat** | Același UPS a enumerat cu acest ID pe un port USB instabil: răspunsuri `Q1`/`F` reale, dar doar 9–60 % din interogări (erori USB 31/995). Pe portul bun a apărut ca `0665:5161`. |
| `megatec-usb-string` | descriptori text USB, `0001:0000` „MEC0003” | **Confirmat** | Cu cererile identice programului producătorului (captură USB, vezi `PROTOCOL.md` §6b): **20/20 citiri `Q1` proaspete în 2 min** (25.11.2026, 15:53–15:55), `F` = `#230.0 004 024.0 50.0`, `I` = `V32`, `BL` = procent baterie. Trecerea pe baterie și înapoi observată (26.11.2026). Comenzi verificate: avertizor `0x07`, test 10 s `0x04`, întreținere `0x05`, anulare `0x0B`. Cauza datelor „înghețate” de dinainte: `BL` cerut cu langid `0x0409` în loc de `0x0408`. |
| `hid-power-device` | standard USB HID Power Device (pagini 0x84/0x85) | **Neconfirmat** | Implementat după specificația USB HID Power Device; nu a fost disponibil niciun UPS din această familie. Testele automate acoperă doar logica de mapare/scalare. |

## Modele

| Model (profil) | USB | Stare | Observații |
|---|---|---|---|
| UPS 1100 VA (eticheta; confirmat de utilizator) cu interfață Richcomm | `0665:5161` | **Confirmat** | Placa raportează la `F` **220 V / 3 A / 12 V – aceleași valori ca la primul UPS testat**, deci valorile nominale Richcomm sunt generice și nu identifică modelul (3 A × 220 V ≈ 650 VA ≠ 1100 VA). Baterie: un bloc de 12 V (13,6 V în priză, 12,2 V pe baterie). Numele se setează per dispozitiv. |
| primul UPS Richcomm testat (model necunoscut; afișat greșit „650 VA” după `F`) | `0665:5161` / `0925:1234` | **Confirmat protocolul** | 220 V / 3 A / baterie 12 V / 50 Hz. Sarcina (0–1 %) și temperatura (30,8 °C) sunt valori fixe → afișate „indisponibilă”. Bateria scade rapid pe baterie (13,0 → 11,8 V în ~1 min; UPS oprit după ~2 min) – posibil acumulator uzat. |
| UPS cu interfață MEC0003 (`mec0003-usb`), UPS online | `0001:0000` | **Confirmat** | **Două baterii de 12 V (24 V)** – raportat de UPS (`F`) și confirmat de utilizator. Tensiunea bateriei e raportată **pe celulă** (2,17–2,24 V în priză) → afișată × 12 celule (ex. 2,24 V → 26,9 V); numărul de celule nu e trimis, se calculează din 24 V. Procentul bateriei vine direct de la UPS (`BL`). Tensiunea de rețea, ieșirea, frecvența și temperatura se citesc corect. **Sarcina** a fost 0 % la toate citirile (doar un încărcător mic conectat) – neverificat dacă UPS-ul o măsoară. **Ocolirea (bypass)**: activarea din butoanele UPS-ului nu a schimbat biții de stare, iar ieșirea a rămas stabilizată la 230 V → bitul de ocolire nu a putut fi verificat pe acest model. Comanda „Shutdown stop output” a programului producătorului (`0x18`) nu a avut efect (de 2 ori) și nu e oferită. |
| Celelalte ~30 de modele ale firmei | ? | **Neverificate** | Vor fi identificate automat la conectare; cele nerecunoscute generează raport de diagnostic (vezi `ADAUGARE_MODELE.md`). |

## Drivere Windows

Nu este folosit și nu este necesar niciun driver în afara driverului HID inclus în Windows (`input.inf`, `HidUsb`).
Pachetul original nu conține drivere (vezi `INVENTAR_PACHET_ORIGINAL.md`). În timpul investigației a fost instalat
temporar WinUSB (Zadig) pe UPS-ul Richcomm, apoi **eliminat complet** (pachetul `oem196.inf` și certificatul libwdi
șterse; dispozitivul a revenit la `input.inf`).
