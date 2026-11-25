# Protocolul de comunicare UPS (Richcomm USB → Megatec)

Documentație proprie, rezultată din măsurători pe UPS-ul real și din analiza de interoperabilitate
a PowerManager II (Richcomm). Nu conține cod sau resurse din PowerManager.

## 1. Dispozitivul USB

| VID:PID     | Descriere raportată         | Observații |
|-------------|-----------------------------|------------|
| `0925:1234` | `RICHCOMM` / `UPS USB Mon V2.0` | aceeași placă; pe un port USB defect a enumerat așa și a comunicat foarte prost |
| `0665:5161` | (fără string-uri)            | același UPS pe alt port; comunicare 100% fiabilă, ~0,25 s/răspuns |

- Clasă HID, usage page `0xFF00` (vendor), usage `0x01`.
- Rapoarte: input 65 B, output 65 B (1 octet report-ID `0x00` + 64 octeți), fără feature reports.
- Driver Windows: cel generic HID (`input.inf`), **nu necesită driver propriu**.
- Windows NU îl vede ca „baterie” (nu e clasa HID Power Device).

## 2. Încadrarea rapoartelor HID (după report-ID 0x00)

Toate rapoartele OUT au 64 de octeți de date. **Octeții neutilizați se umplu ALEATOR.**
Cipul ignoră un raport identic cu precedentul — cu umplutură de zerouri, comenzile repetate se pierd.

| Direcție | Octet 0          | Următorii octeți | Semnificație |
|----------|------------------|------------------|--------------|
| OUT      | `0x80`           | `500000 / baud`  | setează viteza UART (2400 baud → `0xD0`) |
| OUT      | `0xA0 \| len`    | `len` octeți     | trimite octeți pe UART către placa UPS (len ≤ 32) |
| OUT      | `cmd` (< `0x80`) | 3 octeți arg.    | comandă către cip (vezi §4) |
| IN       | `0x80 \| len` (bitul `0x40` poate fi setat) | `len` octeți (len = `b0 & 0x3F`) | octeți primiți pe UART de la UPS |
| IN       | `< 0x80`         | …                | răspuns al cipului la o comandă de cip |

Secvență de pornire: `80 D0` (2400 baud), apoi comenzi Megatec încadrate `A0|len`.

## 3. Protocolul UPS: Megatec (2400 8N1)

Doar comenzile de **citire** sunt folosite de aplicație:

| Comandă | Răspuns (exemplu real) | Câmpuri |
|---------|------------------------|---------|
| `Q1\r`  | `(232.0 000.0 231.0 000 50.0 13.6 30.8 00001001` | Vin, Vfault, Vout, Load %, Hz, Vbat, Temp °C, biți stare |
| `F\r`   | `#220.0 003 12.00 50.0` | V nominal, I nominal, V baterie nominal, Hz nominal |
| `I\r`   | (fără răspuns la acest model) | producător/model |

Biți de stare Q1 (stânga → dreapta, b7..b0):

| Bit | Semnificație |
|-----|--------------|
| b7  | rețea căzută (UPS pe baterie) |
| b6  | baterie descărcată |
| b5  | boost/buck (AVR) activ |
| b4  | UPS defect |
| b3  | UPS line-interactive / standby |
| b2  | test în desfășurare |
| b1  | oprire programată activă |
| b0  | beeper activ |

Comenzi de **control** Megatec (NU sunt trimise de aplicație fără acțiune explicită a utilizatorului):
`T\r`, `TL\r`, `T<n>\r` (test baterie), `CT\r` (anulare test), `S<n>\r`, `S<n>R<m>\r` (oprire/repornire UPS),
`C\r` (anulare oprire), `Q\r` (comută beeper-ul).

### Observații pe modelul testat
- Sarcina raportată e mereu `000`/`001` și temperatura fixă `30.8` → probabil nemăsurate.
- Vbat în priză = 13,6 V (tensiunea de întreținere a încărcătorului, nu a bateriei în repaus).
- Pe baterie: 13,0 V imediat, 12,3 V / 11,8 V după ~1 min.
- Rating: 220 V, 3 A (~650 VA), baterie 12 V (6 celule), 50 Hz.

## 4. Comenzi ale cipului (folosite de PowerManager pentru varianta „smart chip”)

Încadrare: `cmd a1 a2 a3` (4 octeți), răspuns 6 octeți, numerele în BCD.
- `01`, `02`, `03`: citiri de stare (răspuns `01` = ecou, valori BCD × 0,1, biți de stare `0x20`/`0x40`).
- `04`, `05`, `15`: informații de produs.
- `40` + 63 octeți aleatori: identificare cip (răspuns 64 octeți, conține „Rev: …”).
- `0D`–`14`: **comenzi de control — nu se trimit.**

Pe UPS-ul testat, comenzile `01/02/03` nu au primit răspuns; tot traficul util e Megatec pe UART.

## 5. Fiabilitate
- Pe portul USB bun: 15/15 răspunsuri `Q1`, latență ~0,25 s, interogare la ~1 s e ok.
- Pe portul problematic: ~9–50% răspunsuri, erori de scriere `31` (ERROR_GEN_FAILURE) și `995`.
- PowerManager repornește dispozitivul (disable/enable prin SetupAPI) după 3 citiri eșuate;
  echivalent: `pnputil /restart-device <InstanceId>` (cere drepturi de administrator).

## 6. Calculul procentului bateriei (plumb-acid)
Tensiune pe celulă = Vbat / (Vbat_nominal / 2).
- În priză și ≥ 2,20 V/celulă → 100% (întreținere).
- În priză sub prag → se încarcă: (V/celulă − 0,10) mapat 1,75 → 0%, 2,12 → 100%.
- Pe baterie: 1,75 V/celulă → 0%, 2,12 V/celulă → 100% (sub sarcină, aproximativ).
