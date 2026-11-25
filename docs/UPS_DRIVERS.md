# Familii de „drivere” UPS – prezentare completă

Un UPS nu are de fapt un „driver” Windows propriu: aproape toate apar ca dispozitiv **HID** (driverul generic
Windows) sau ca **port serial COM**. Ce diferă de la un model la altul sunt **două straturi**:

1. **Transportul** – cum ajung octeții de la PC la placa UPS-ului (USB HID în diverse feluri, serial, rețea).
2. **Protocolul** – limba vorbită de placa UPS-ului (Megatec Q1, Voltronic, HID Power Device, APC Smart, SNMP…).

Programele producătorilor (PowerManager, ViewPower, UPSilon, WinPower, PowerChute…) sunt doar combinații
transport + protocol. O aplicație universală trebuie să implementeze fiecare strat o singură dată și să le
combine automat la detectare.

Sursa principală de cunoștințe publice: proiectul open-source **Network UPS Tools (NUT)**, care suportă câteva
mii de modele. Codul NUT este licențiat GPL – **nu îl copiem**; folosim doar informațiile de protocol (fapte),
reimplementate de la zero, plus măsurătorile proprii.

---

## A. USB – HID Power Device (standard USB, „usbhid-ups” în NUT)

| | |
|---|---|
| Cum se recunoaște | HID cu usage page **0x84** (Power Device) / **0x85** (Battery System) |
| Date | **procent baterie real**, autonomie estimată, tensiuni, sarcină, stare, uneori temperatură |
| Windows | le recunoaște singur ca „baterie” (pictograma de baterie din bara de sistem) |
| Producători tipici | APC/Schneider (VID 051D), Eaton/MGE (0463), CyberPower (0764), Tripp Lite (09AE), Belkin (050D), Liebert/Vertiv (10AF), PowerCOM (0D9F), Delta (05DD) și multe altele |
| Implementare | citire rapoarte HID standard (HidP_GetUsageValue) – un singur driver acoperă toți producătorii |
| Status în aplicație | **de implementat (prioritate mare)** |

## B. USB – familia Megatec / „Q1” (nutdrv_qx / blazer_usb în NUT)

Majoritatea UPS-urilor ieftine și „no-name”. Protocolul de bază este **Megatec**:
`Q1` → `(Vin Vfault Vout Load Hz Vbat Temp b7..b0`, `F` → valori nominale, `I` → producător.
Diferă doar **felul în care comanda ajunge pe USB**:

| Transport USB | VID:PID tipic | Cum se trimite o comandă | Status |
|---|---|---|---|
| **Richcomm HID→UART** | `0925:1234`, `0665:5161` | raport HID 64 B: `A0+len` + text, umplutură aleatoare; răspuns `80+len` | **implementat și testat** (UPS 650 VA) |
| **Descriptori text USB** („krauler / fabula / hunnox / snr / fuji”) | `0001:0000` (produs `MEC0003`, `ATCL FOR UPS` etc.) | comanda = cerere de *string descriptor* cu un index: Q1=`0x03`, F=`0x0D`, I=`0x0C` | **testat azi în citire** (UPS „MEC0003”) – de integrat |
| Cypress HID (8 octeți) | `0665:5161` la alte UPS-uri | SET_REPORT 8 B + citire întrerupere | de implementat |
| Phoenixtec / Ippon / Ablerex / Armac / alte variante | `06DA:xxxx` etc. | variații ale celor de mai sus | de implementat la nevoie |

Peste aceleași transporturi pot rula și variante de protocol: **Voltronic** (`QPI`, `QGS`, `QMOD`, `QBV`…,
UPS-uri online), **Mustek**, **Bestups**, **Zinto**, **Hunnox** (`BL` = procent baterie). Aplicația le alege
încercând, la conectare, doar interogări de citire.

> Atenție: în aceste tabele unele indexuri/comenzi sunt **de control** (test baterie, beeper, anulare,
> oprire UPS). Aplicația trimite automat **doar interogări**. Comenzile de control vor exista doar ca acțiuni
> explicite ale utilizatorului.

## C. Serial (RS-232 sau adaptor USB-serial, port COM)

| Protocol | UPS-uri |
|---|---|
| Megatec Q1 / Voltronic | aceleași familii ca la B, dar pe cablu serial (2400 8N1) |
| APC Smart (`Y`, `B`, `f`…) | APC Smart-UPS mai vechi |
| Altele (Microdowell, Riello, Socomec, Powercom serial…) | la nevoie |

Status: **de implementat** – transportul serial e simplu, protocoalele sunt cele de mai sus.

## D. Rețea

| Variantă | Detalii |
|---|---|
| **SNMP** – UPS-MIB standard (RFC 1628) | aproape toate plăcile de rețea pentru UPS; + MIB-uri proprii APC, Eaton |
| Server NUT (`upsd`, port 3493) | integrare cu instalații NUT existente |
| Web/JSON proprii | plăci de rețea specifice (Richcomm NetMate etc.) |

Status: **de implementat** (SNMP v1/v2c ca prioritate).

## E. „Dry contact” (doar semnale)

Doar „în priză / pe baterie / baterie descărcată”, fără valori. Exemplu: modul dry-contact Richcomm.
Status: **parțial** (biții de stare din familia B).

---

## Ce date oferă fiecare familie

| Familie | Procent baterie | Autonomie | Tensiuni | Sarcină | Stare |
|---|---|---|---|---|---|
| A. HID Power Device | real (raportat de UPS) | da | da | da | da |
| B/C. Megatec Q1 | **estimat din tensiune** | nu (estimabilă) | da | uneori fixă | da |
| B/C. Voltronic | real (QGS/QBV) la multe modele | uneori | da | da | da |
| B. Hunnox `BL` | real | nu | da | da | da |
| D. SNMP UPS-MIB | real | da | da | da | da |
| E. Dry contact | nu | nu | nu | nu | da |

---

## UPS-uri identificate până acum

| UPS | USB | Transport | Protocol | Observații |
|---|---|---|---|---|
| UPS 650 VA (Richcomm, PowerManager II) | `0665:5161` / `0925:1234` | Richcomm HID→UART | Megatec Q1/F | 220 V / 3 A / 12 V; sarcina și temperatura fixe; pe un port USB comunicare instabilă |
| UPS „MEC0003” | `0001:0000` | descriptori text USB | Megatec Q1/I | tensiunea bateriei raportată **pe celulă** (1,94 V); `F` nu răspunde corect; firmware „V32” |

## Planul aplicației „universale”

1. **Scanner de detectare**: listează toate HID-urile, porturile COM (și, opțional, IP-uri), le clasifică
   după usage page / VID:PID / nume produs și încearcă **doar interogări de citire** pentru a găsi
   combinația transport + protocol care răspunde.
2. **Drivere pe straturi** în `UpsMonitor.Core`: `Transport` (Richcomm, String-descriptor, Cypress, Serial, SNMP)
   × `Protocol` (Megatec, Voltronic, HID-PDC, APC Smart).
3. **Catalog de modele** (`ups_models.json`): fiecare model al firmei = nume, transport, protocol, praguri baterie,
   ce valori sunt reale. Modelele necunoscute merg cu profil generic după detectare.
4. Prioritate: A (HID Power Device) → B (string-descriptor MEC0003, Cypress) → C (serial) → D (SNMP).
