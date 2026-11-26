# Adăugarea suportului pentru un model UPS nou

Aplicația **nu trebuie recompilată și nici reinstalată** pentru un UPS nou. Există trei situații:

## 1. Automat (cel mai des)

La conectarea cablului USB, aplicația:
1. vede dispozitivul imediat (notificare Plug and Play) și verifică dacă poate fi un UPS (pagină HID 0x84/0x85/0x86,
   producător cunoscut de interfețe UPS sau „UPS” în nume) – mouse-uri, tastaturi, camere **nu sunt atinse**;
2. încearcă pe rând protocoalele cunoscute, **doar cu interogări de citire**;
3. la primul răspuns valid creează un profil `auto-…` în `ups_models.learned.json` și pornește monitorizarea.
   Cardul UPS-ului arată „Recunoscut parțial: protocol identificat automat, model neconfirmat”.

## Important: cipul USB nu este modelul

VID:PID identifică **cipul USB**, nu modelul de UPS: zeci de modele pot avea același cip (ex. Richcomm `0665:5161`).
De aceea profilurile din catalogul inclus sunt **profiluri de interfață** – știu doar cum se comunică. Numele afișat
se construiește din ce raportează fiecare UPS: „UPS 650 VA · baterie 12 V (interfață Richcomm USB)”, din comanda `F`
(220 V × 3 A ≈ 650 VA, baterie 12 V). Un model exact se adaugă ca **variantă** (mai jos).

## 2. Confirmarea unui model (variantă în catalogul firmei)

Pentru ca un model să apară ca „Model recunoscut”, cu nume și praguri corecte, adaugă-l în fișierul de catalog al firmei:

- serviciu Windows: `%ProgramData%\UpsMonitor\ups_models.json`
- mod local (fără serviciu): `%LocalAppData%\UpsMonitor\ups_models.json`

Format (același ca `src/UpsMonitor.Core/Profiles/ups_models.json`; comentariile `//` sunt permise):

```json
{
  "models": [
    {
      "id": "firma-ups-1000va",
      "displayName": "UPS 1000 VA (model X)",
      "driver": "megatec-richcomm-hid",
      "usb": [ { "vid": "0665", "pid": "5161", "product": null } ],
      // valorile nominale raportate de UPS (upsmon scan --probe → "nominal: …"); câmpurile lipsă nu se verifică
      "rating": { "voltage": 220, "current": 5, "batteryVoltage": 24 },
      "pollIntervalMs": 1000,
      "replyTimeoutMs": 3000,
      "battery": { "nominalVoltage": 24 },
      "loadMeasured": true,
      "temperatureMeasured": false,
      "notes": "Confirmat pe hardware la 2026-12-01."
    }
  ]
}
```

| Câmp | Semnificație |
|---|---|
| `driver` | `megatec-richcomm-hid`, `megatec-usb-string`, `hid-power-device` |
| `usb` | VID/PID în hex; `product` (opțional) diferențiază cipuri care împart același VID:PID (ex. `0001:0000` + `MEC0003`) |
| `battery.nominalVoltage` | 12, 24, 36, 48… (folosit la estimarea procentului din tensiune) |
| `loadMeasured` / `temperatureMeasured` | `false` dacă UPS-ul trimite o valoare fixă → afișată „indisponibilă” |

Fără `rating`, intrarea ar fi aplicată **tuturor** UPS-urilor cu acel cip – folosește `rating` pentru modele.

### UPS-uri care nu raportează valorile nominale (ex. MEC0003)

Plăcile Richcomm nu trimit numele modelului, iar curentul din `F` nu corespunde puterii (1100 VA → „3 A”,
3100 VA → „5 A”); MEC0003 nu răspunde deloc la `F`. Pentru ele, numele și bateria se dau în `settings.json`,
potrivite după **amprenta plăcii** (rândul „Amprentă placă” din fereastră sau `upsmon scan --probe`):

```json
"devices": [
  { "displayName": "UPS 1100 VA", "match": { "vidPid": "0665:5161", "current": 3, "batteryVoltage": 12 } },
  { "displayName": "UPS 3100 VA", "match": { "vidPid": "0665:5161", "firmware": "V3.65", "current": 5, "batteryVoltage": 24 } },
  { "batteryNominalVoltage": 24,  "match": { "vidPid": "0001:0000", "firmware": "V32" } }
]
```

- Câmpurile din `match` lipsă nu se verifică; dacă se potrivesc mai multe intrări, câștigă cea mai specifică.
- Setarea se aplică oricărui UPS cu aceeași amprentă, **pe orice port USB** – deci tuturor unităților aceluiași model.
- Potrivirea după `id` funcționează doar la UPS-urile care au număr de serie USB (`"id": "VIDPID-serie"`);
  pentru celelalte, id-ul depinde de port și **este ignorat**, ca un alt UPS pus pe același port să nu preia setarea.

Profilul `auto-…` generat automat poate fi copiat în acest fișier și corectat. Aplicația citește catalogul la pornire
(repornește serviciul sau aplicația din tray după modificare).

## 3. UPS nerecunoscut (niciun protocol nu răspunde)

Aplicația îl afișează ca **„DISPOZITIV NERECUNOSCUT”** și salvează un raport JSON în
`…\UpsMonitor\logs\diagnostics\unknown-VID-PID-data.json` (buton „Deschide raportul de diagnostic”).
Raportul se poate genera și manual:

```powershell
upsmon report C:\ups-diagnostic
```

Raportul conține: VID/PID, ID-ul Windows, producător/produs/serie, dimensiunile rapoartelor HID, structura HID
completă (pagini/usage-uri/colecții), răspunsurile la interogările de citire și rezultatul fiecărei încercări de protocol.
**Nu** se instalează niciun driver și nu se trimit comenzi de control.

Pe baza raportului, un dezvoltator decide:
- dacă e o variantă a unui protocol existent → doar un profil nou (pasul 2);
- dacă e o familie nouă de interfață → un driver nou în `src/UpsMonitor.Core/Drivers` (o singură dată pentru toată familia).

## Verificarea unui UPS necunoscut – pași

1. Conectează UPS-ul **în priză și pornit**, apoi cablul USB direct la PC (fără hub). Dacă apar erori, încearcă alt port.
2. `upsmon scan --probe` – arată dispozitivul, profilul ales și valorile citite.
3. `upsmon detect` – forțează identificarea automată și arată fiecare încercare.
4. Scoate UPS-ul din priză 20–30 s: starea trebuie să treacă în „PE BATERIE”, apoi înapoi. Notează valorile.
5. Dacă nu e recunoscut: `upsmon report` și trimite fișierul JSON.
6. După confirmare, adaugă profilul în catalogul firmei (pasul 2).
