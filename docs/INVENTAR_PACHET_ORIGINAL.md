# Inventarul pachetului original PowerManager II

Sursa: `Downloads\powermanager-ii-en.rar` (72 290 349 B) → `PowerManagerⅡ（EN）\setup.exe` (70 653 207 B, Inno Setup 5.4.2,
**nesemnat digital**) + `PowermanagerII(EN)-20241204.pdf` (manual). Instalatorul cere număr de serie de pe CD-ul UPS-ului;
nu a fost instalat. Fișierele au fost doar despachetate (innoextract 1.9) și analizate static, fără a fi rulate.

## Concluzie

| Categorie | Ce conține pachetul |
|---|---|
| **Drivere Windows (INF/SYS/CAT)** | **niciunul**. Pachetul nu instalează niciun driver de kernel. |
| Acces la UPS | prin driverul **HID standard Windows** (`hid.dll`, `input.inf`) și prin porturi COM (`\\.\COMx`). |
| Aplicație | `PowerManager.exe`, `PMService.exe` (serviciu), `PMSysTray.exe`, `PMConfig.dll` etc. – MFC, **32 de biți (x86)**, nesemnate. |
| Utilitare producător | `Close95.exe`, `Closent.exe`, `ExitWin.exe` (oprire PC), `SendMsg.exe`, `SvrConfig.exe`, `Appinfo.exe`. |
| Componente terțe | controale ActiveX GMS (semnate Global Majic Software), `mfc42.dll`, `libmySQL.dll`. |
| Licențiere | `rcverifycode.dll`, `rcdes.dll` (verificarea numărului de serie). |

Pentru Windows 11 asta înseamnă: **nu există niciun driver de instalat sau de portat**. Aplicația nouă folosește direct
driverul HID inclus în Windows, fără semnături de driver, fără Secure Boot dezactivat, fără componente ascunse.

## Componentele care comunică cu UPS-ul (analizate)

| Fișier | Versiune | Arh. | Rol | Identificatori hardware |
|---|---|---|---|---|
| `RCUsbHidComm.dll` | 1.0.26.233 | x86 | punte USB-HID → UART: rapoarte de 64 B, `0x80` viteză, `0xA0+len` date, umplutură aleatoare | – |
| `RCUpsCom.dll` | 1.0.51.70 | x86 | protocol **Megatec** (`Q1`, `F`, `I`, `T`, `S..R..`, `C`, `Q`) pe USB sau COM; detectează UPS-ul trimițând `Q1` | **USB `0925:1234`, USB `0665:5161`** (fixate în cod) |
| `RCUpsUsb.dll` | 1.0.70.95 | x86 | variantă „cip inteligent”: comenzi `01`–`05`, `15` (citire) și `0D`–`14` (control) | prin `RCUsbHidComm` |
| `RCComm.dll` | 1.2.39.78 | x86 | port serial COM | `\\.\COM%d` |
| `UsbHidComm.dll`, `RCUsbComm.dll` | 1.0.0.8 / 1.0.22.63 | x86 | acces HID generic | – |
| `USBSoftAgent.dll` | 1.0.4.16 | x86 | agent de rețea (UDP) | – |
| `PMService.exe` | 1.0.374.218 | x86 | serviciul: polaritate semnale dry-contact, praguri, oprire PC | – |

Lista completă (63 de fișiere executabile, toate x86; nesemnate cu excepția controalelor ActiveX GMS) se regenerează cu:

```powershell
innoextract -d pm2_extracted setup.exe
python prototype-python\tools\pm2_inventory.py pm2_extracted
```

Tabelul de mai sus păstrează doar componentele relevante pentru comunicare.

## Ce s-a păstrat din programul vechi în aplicația nouă

| Funcție PowerManager II | Aplicația nouă |
|---|---|
| Citire UPS prin USB Richcomm (`0925:1234`, `0665:5161`) | da – driver `megatec-richcomm-hid` (testat pe hardware) |
| Protocol Megatec Q1/F | da (doar comenzile de citire) |
| Alarmă la cădere de rețea / baterie descărcată | da – notificări, jurnal |
| Oprirea PC-ului (după X min pe baterie / baterie descărcată), cu avertizare | da – cu numărătoare și anulare; mod test (`dryRun`) |
| Istoric date și evenimente | da – `events.jsonl`, `history-AAAA-LL.csv` |
| Comenzi de control UPS (test baterie, oprire UPS, beeper) | **nu** – intenționat; ar schimba starea UPS-ului |
| Email / SMS / mesaje în rețea | nu încă |
| Port serial COM, plăci de rețea | nu (toate modelele firmei folosesc USB) |
