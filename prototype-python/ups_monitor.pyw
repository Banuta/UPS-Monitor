"""
Monitor UPS - Richcomm "UPS USB Mon V2.0" (USB 0925:1234 sau 0665:5161) - Windows.

Cipul Richcomm este o punte USB-HID -> serial (UART). In spatele lui, placa UPS-ului
vorbeste protocolul Megatec la 2400 baud (descifrat din PowerManager II:
RCUpsCom.dll / RCUsbHidComm.dll).

Rapoarte HID (dupa report-ID 0):
  TX  80 D0                 -> seteaza UART la 2400 baud (500000/2400 = 0xD0)
  TX  A0+len <date>         -> trimite octeti pe UART catre UPS
  RX  80+len(+0x40) <date>  -> octeti primiti pe UART de la UPS
Comenzi Megatec folosite (DOAR citire):
  Q1\r -> (Vin Vfault Vout Load% Hz Vbat Temp b7..b0
  F\r  -> #Vnom Inom Vbat_nom Hz
Comenzile de control (T, S, C, Q etc.) NU sunt trimise niciodata.

Procentul bateriei este calculat din tensiunea MASURATA a bateriei (nu din timp).

Rulare: dublu-click pe fisier, sau:  python ups_monitor.pyw
"""
import ctypes, ctypes.wintypes as wt, threading, queue, time, os, datetime, re
import tkinter as tk
from tkinter import ttk

# Acelasi UPS a aparut cu ambele identitati (in functie de port); PowerManager II le incearca pe amandoua.
DEVICE_IDS = [("0665", "5161"), ("0925", "1234")]
POLL_SECONDS = 1          # pauza dupa un raspuns reusit
REPLY_TIMEOUT = 4.0       # asteptare raspuns; UPS-ul raspunde cel mai des la ~4 s intre interogari
                          # (masurat: interogarile mai dese sunt ignorate de placa UPS-ului)
STALE_SECONDS = 60        # fara raspuns atata timp -> "UPS nu raspunde" (pauze reale de pana la ~25 s)
# Plumb-acid, tensiune pe celula: 0% / 100% in repaus/descarcare
CELL_EMPTY, CELL_FULL = 1.75, 2.12
CELL_FLOAT = 2.20         # >= asta in priza = incarcator in regim de intretinere (baterie plina)
CELL_CHARGE_OFFSET = 0.10 # cat "umfla" incarcatorul tensiunea pe celula cand incarca
LOG_FILE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "ups_events.log")
SAFE_COMMANDS = (b"Q1\r", b"F\r")

# ------------------------------------------------------------------ HID (Windows)
hid = ctypes.WinDLL("hid.dll")
setupapi = ctypes.WinDLL("setupapi.dll")
k32 = ctypes.WinDLL("kernel32.dll", use_last_error=True)
INVALID = wt.HANDLE(-1).value

class GUID(ctypes.Structure):
    _fields_ = [("Data1", wt.DWORD), ("Data2", wt.WORD), ("Data3", wt.WORD), ("Data4", ctypes.c_ubyte * 8)]

class SP_DEVICE_INTERFACE_DATA(ctypes.Structure):
    _fields_ = [("cbSize", wt.DWORD), ("InterfaceClassGuid", GUID), ("Flags", wt.DWORD), ("Reserved", ctypes.c_void_p)]

setupapi.SetupDiGetClassDevsW.restype = ctypes.c_void_p
setupapi.SetupDiGetClassDevsW.argtypes = [ctypes.POINTER(GUID), wt.LPCWSTR, wt.HWND, wt.DWORD]
setupapi.SetupDiEnumDeviceInterfaces.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.POINTER(GUID), wt.DWORD, ctypes.POINTER(SP_DEVICE_INTERFACE_DATA)]
setupapi.SetupDiGetDeviceInterfaceDetailW.argtypes = [ctypes.c_void_p, ctypes.POINTER(SP_DEVICE_INTERFACE_DATA), ctypes.c_void_p, wt.DWORD, ctypes.POINTER(wt.DWORD), ctypes.c_void_p]
setupapi.SetupDiDestroyDeviceInfoList.argtypes = [ctypes.c_void_p]
k32.CreateFileW.restype = wt.HANDLE
k32.CreateFileW.argtypes = [wt.LPCWSTR, wt.DWORD, wt.DWORD, ctypes.c_void_p, wt.DWORD, wt.DWORD, wt.HANDLE]
k32.CloseHandle.argtypes = [wt.HANDLE]
k32.ReadFile.argtypes = [wt.HANDLE, ctypes.c_void_p, wt.DWORD, ctypes.POINTER(wt.DWORD), ctypes.c_void_p]
k32.WriteFile.argtypes = [wt.HANDLE, ctypes.c_void_p, wt.DWORD, ctypes.POINTER(wt.DWORD), ctypes.c_void_p]
k32.CancelIoEx.argtypes = [wt.HANDLE, ctypes.c_void_p]

def find_ups_path():
    g = GUID(); hid.HidD_GetHidGuid(ctypes.byref(g))
    h = setupapi.SetupDiGetClassDevsW(ctypes.byref(g), None, None, 0x12)
    try:
        i = 0
        while True:
            d = SP_DEVICE_INTERFACE_DATA(); d.cbSize = ctypes.sizeof(d)
            if not setupapi.SetupDiEnumDeviceInterfaces(h, None, ctypes.byref(g), i, ctypes.byref(d)):
                return None
            i += 1
            need = wt.DWORD()
            setupapi.SetupDiGetDeviceInterfaceDetailW(h, ctypes.byref(d), None, 0, ctypes.byref(need), None)
            buf = ctypes.create_string_buffer(need.value)
            ctypes.cast(buf, ctypes.POINTER(wt.DWORD))[0] = 8 if ctypes.sizeof(ctypes.c_void_p) == 8 else 6
            if setupapi.SetupDiGetDeviceInterfaceDetailW(h, ctypes.byref(d), buf, need, None, None):
                path = ctypes.wstring_at(ctypes.addressof(buf) + 4)
                if any(f"vid_{v}&pid_{p}" in path.lower() for v, p in DEVICE_IDS):
                    return path
    finally:
        setupapi.SetupDiDestroyDeviceInfoList(h)

def open_handle(path):
    h = k32.CreateFileW(path, 0xC0000000, 3, None, 3, 0, None)
    return None if h in (None, INVALID) else h

# ------------------------------------------------------------------ Megatec parsing
def parse_q1(line):
    # (232.0 000.0 231.0 000 50.0 13.6 30.8 00001001
    m = re.match(r"\((\d+\.?\d*) (\d+\.?\d*) (\d+\.?\d*) (\d+) (\d+\.?\d*) (\d+\.?\d*) (-?\d+\.?\d*) ([01]{8})", line)
    if not m: return None
    v = m.groups(); bits = v[7]
    return {"vin": float(v[0]), "vfault": float(v[1]), "vout": float(v[2]), "load": int(v[3]),
            "freq": float(v[4]), "vbat": float(v[5]), "temp": float(v[6]), "bits": bits,
            "on_battery": bits[0] == "1", "batt_low": bits[1] == "1", "avr": bits[2] == "1",
            "ups_fail": bits[3] == "1", "standby": bits[4] == "1", "testing": bits[5] == "1",
            "shutdown": bits[6] == "1", "beeper": bits[7] == "1"}

def parse_f(line):
    # #220.0 003 12.00 50.0
    m = re.match(r"#(\d+\.?\d*) (\d+\.?\d*) (\d+\.?\d*) (\d+\.?\d*)", line)
    if not m: return None
    return {"vnom": float(m.group(1)), "inom": float(m.group(2)), "vbat_nom": float(m.group(3)), "fnom": float(m.group(4))}

def battery_estimate(vbat, vbat_nom, on_battery):
    """Returneaza (procent, mod) din tensiunea masurata.
    mod: 'float' = in priza, incarcator la intretinere (plina)
         'charging' = in priza, se incarca (tensiune corectata cu efectul incarcatorului)
         'discharge' = pe baterie, sub sarcina"""
    cells = max(1, round(vbat_nom / 2.0))
    # unele UPS-uri raporteaza tensiunea pe celula (ex. 2.27), altele pe baterie (13.6)
    per_cell = vbat if vbat < 3.0 else vbat / cells
    if not on_battery:
        if per_cell >= CELL_FLOAT:
            return 100, "float"
        per_cell -= CELL_CHARGE_OFFSET
        mode = "charging"
    else:
        mode = "discharge"
    pct = (per_cell - CELL_EMPTY) / (CELL_FULL - CELL_EMPTY) * 100
    return int(max(0, min(100, round(pct)))), mode

def battery_percent(vbat, vbat_nom, on_battery=True):
    return battery_estimate(vbat, vbat_nom, on_battery)[0]

DEBUG_FILE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "ups_debug.log")
_dbg_lock = threading.Lock()
def dbg(msg):
    """Jurnal tehnic (TX/RX/erori) pentru diagnosticare; se roteste la ~2 MB."""
    try:
        with _dbg_lock:
            if os.path.exists(DEBUG_FILE) and os.path.getsize(DEBUG_FILE) > 2_000_000:
                os.replace(DEBUG_FILE, DEBUG_FILE + ".old")
            with open(DEBUG_FILE, "a", encoding="utf-8") as f:
                f.write(f"{datetime.datetime.now():%Y-%m-%d %H:%M:%S.%f}"[:-3] + f"  {msg}\n")
    except OSError:
        pass

# ------------------------------------------------------------------ worker
class UpsWorker(threading.Thread):
    """Vorbeste cu UPS-ul; pune in coada: ("conn", bool), ("q1", dict), ("f", dict), ("raw", str)."""
    def __init__(self, q):
        super().__init__(daemon=True); self.q = q
        self.enabled = threading.Event(); self.enabled.set()

    def run(self):
        while True:
            self.enabled.wait()
            path = find_ups_path()
            hw = open_handle(path) if path else None
            hr = open_handle(path) if path else None
            if not (hw and hr):
                for x in (hw, hr):
                    if x: k32.CloseHandle(x)
                dbg(f"open failed path={path!r} err={ctypes.get_last_error()}")
                self.q.put(("conn", False)); time.sleep(3); continue
            dbg("device opened")
            self.q.put(("conn", True))
            alive = threading.Event(); alive.set()
            self.reply = threading.Event()
            threading.Thread(target=self._reader, args=(hr, alive), daemon=True).start()
            self._report(hw, [0x80, 500000 // 2400])          # UART 2400 baud
            time.sleep(0.3)
            have_f = False; n = 0
            while alive.is_set() and self.enabled.is_set():
                # o singura interogare in asteptare; retrimitere daca nu raspunde
                cmd = b"F\r" if (not have_f or n % 60 == 59) else b"Q1\r"
                self.reply.clear()
                ok = self._send(hw, cmd)
                if not ok: dbg(f"TX {cmd!r} FAILED err={ctypes.get_last_error()}")
                answered = self.reply.wait(REPLY_TIMEOUT)
                dbg(f"TX {cmd!r} -> {'reply' if answered else 'no reply'}")
                if answered and cmd == b"F\r": have_f = True
                n += 1
                pause = POLL_SECONDS if answered else 0.0
                end = time.time() + pause
                while time.time() < end and alive.is_set() and self.enabled.is_set():
                    time.sleep(0.1)
            alive.clear(); k32.CancelIoEx(hr, None)
            k32.CloseHandle(hw); k32.CloseHandle(hr)
            if not self.enabled.is_set():
                self.q.put(("stopped", None))
            elif find_ups_path():
                # dispozitivul e tot acolo: a fost doar o eroare de citire -> redeschidem fara alarma
                dbg("read error, device still present -> reopening")
                self.q.put(("reopen", None))
            else:
                dbg("device gone")
                self.q.put(("conn", False))
            time.sleep(1)

    def _report(self, h, payload):
        # Umplutura ALEATOARE, ca PowerManager II (CoCreateGuid): cipul ignora un raport
        # identic cu precedentul, deci cu umplutura de zerouri majoritatea comenzilor se pierd.
        b = (ctypes.c_ubyte * 65)()
        pad = os.urandom(64)
        for i in range(64): b[1 + i] = pad[i]
        for i, x in enumerate(payload[:64]): b[1 + i] = x
        n = wt.DWORD()
        return bool(k32.WriteFile(h, b, 65, ctypes.byref(n), None))

    def _send(self, h, cmd):
        assert cmd in SAFE_COMMANDS          # niciodata comenzi de control
        return self._report(h, [0xA0 | len(cmd)] + list(cmd))

    def _reader(self, hr, alive):
        buf = bytearray()
        while alive.is_set():
            b = (ctypes.c_ubyte * 65)(); n = wt.DWORD()
            if not k32.ReadFile(hr, b, 65, ctypes.byref(n), None):
                if alive.is_set(): dbg(f"ReadFile failed err={ctypes.get_last_error()}")
                alive.clear(); return
            p = bytes(b[1:n.value])
            if p and p[0] & 0x80:
                dbg(f"RX uart {p[1:1 + (p[0] & 0x3F)]!r}")
            elif p:
                dbg(f"RX chip {p[:8].hex(' ')}")
            if not p or not (p[0] & 0x80): continue
            buf.extend(p[1:1 + (p[0] & 0x3F)])
            while b"\r" in buf:
                line, _, rest = bytes(buf).partition(b"\r"); buf = bytearray(rest)
                s = line.decode("ascii", "replace").strip()
                k = s.find("(") if "(" in s else s.find("#")
                if k > 0: s = s[k:]
                if s.startswith("("):
                    d = parse_q1(s)
                    self.q.put(("q1", d) if d else ("raw", s)); self.reply.set()
                elif s.startswith("#"):
                    d = parse_f(s)
                    self.q.put(("f", d) if d else ("raw", s)); self.reply.set()
                elif s:
                    self.q.put(("raw", s))
            if len(buf) > 512: buf.clear()

# ------------------------------------------------------------------ UI
STATES = {
    "online":  ("#1f9d55", "ÎN PRIZĂ",          "Alimentare normală de la rețea"),
    "battery": ("#d9480f", "PE BATERIE",        "Curent picat – UPS-ul alimentează de pe acumulator"),
    "lowbatt": ("#c92a2a", "BATERIE DESCĂRCATĂ", "UPS-ul se va opri în curând – salvează și închide"),
    "fail":    ("#862e9c", "DEFECT UPS",        "UPS-ul raportează o defecțiune"),
    "wait":    ("#5c677d", "AȘTEPT DATE",       "Interoghez UPS-ul…"),
    "stale":   ("#5c677d", "UPS NU RĂSPUNDE",   "Fără date recente – scoate și pune la loc cablul USB al UPS-ului"),
    "nousb":   ("#868e96", "UPS NECONECTAT",    "Cablul USB al UPS-ului nu este detectat"),
    "stopped": ("#495057", "MONITORIZARE OPRITĂ", "Apasă Pornește pentru a relua"),
}

class App:
    def __init__(self, root):
        self.root = root; self.q = queue.Queue()
        self.state = None; self.since = None; self.last_q1 = None; self.last_q1_time = None
        self.rating = {"vbat_nom": 12.0}; self.prev_flags = None
        root.title("Monitor UPS – Richcomm"); root.geometry("500x640"); root.minsize(460, 600)

        self.banner = tk.Frame(root); self.banner.pack(fill="x")
        self.title_lbl = tk.Label(self.banner, font=("Segoe UI", 24, "bold"), fg="white")
        self.title_lbl.pack(pady=(16, 0))
        self.sub_lbl = tk.Label(self.banner, font=("Segoe UI", 10), fg="white", wraplength=460)
        self.sub_lbl.pack(pady=(2, 14))

        # baterie
        bf = tk.Frame(root, padx=16, pady=10); bf.pack(fill="x")
        tk.Label(bf, text="Acumulator", font=("Segoe UI", 11, "bold")).pack(anchor="w")
        row = tk.Frame(bf); row.pack(fill="x", pady=(4, 0))
        self.pct_lbl = tk.Label(row, text="–%", font=("Segoe UI", 28, "bold"), width=5, anchor="w")
        self.pct_lbl.pack(side="left")
        self.bar = ttk.Progressbar(row, length=300, maximum=100); self.bar.pack(side="left", fill="x", expand=True, padx=(8, 0))
        self.pct_note = tk.Label(bf, text="calculat din tensiunea măsurată a bateriei", font=("Segoe UI", 8), fg="#666")
        self.pct_note.pack(anchor="w")

        # valori
        info = tk.Frame(root, padx=16, pady=6); info.pack(fill="x")
        self.rows = {}
        for key, label in [("vin", "Tensiune rețea:"), ("vout", "Tensiune ieșire:"), ("vbat", "Tensiune baterie:"),
                           ("load", "Sarcină:"), ("freq", "Frecvență:"), ("temp", "Temperatură:"),
                           ("since", "În starea actuală din:"), ("dur", "Durată:"), ("upd", "Ultima citire:"),
                           ("rating", "UPS (nominal):")]:
            r = tk.Frame(info); r.pack(fill="x", pady=1)
            tk.Label(r, text=label, width=20, anchor="w", font=("Segoe UI", 10)).pack(side="left")
            v = tk.Label(r, text="–", anchor="w", font=("Segoe UI", 10, "bold")); v.pack(side="left")
            self.rows[key] = v

        # buton
        bar = tk.Frame(root, padx=16, pady=6); bar.pack(fill="x")
        self.btn = tk.Button(bar, text="⏸  Oprește monitorizarea", font=("Segoe UI", 10, "bold"),
                             width=26, command=self.toggle)
        self.btn.pack(side="left")

        ttk.Label(root, text="Evenimente", padding=(16, 4, 0, 0), font=("Segoe UI", 10, "bold")).pack(anchor="w")
        self.log = tk.Listbox(root, font=("Consolas", 9), height=7, activestyle="none")
        self.log.pack(fill="both", expand=True, padx=16, pady=(2, 12))

        self.set_state("wait", "Pornire monitor")
        self.worker = UpsWorker(self.q); self.worker.start()
        self.root.after(200, self.pump); self.root.after(1000, self.tick)

    # --------------------------------------------------------------
    def toggle(self):
        if self.worker.enabled.is_set():
            self.worker.enabled.clear()
            self.btn.config(text="▶  Pornește monitorizarea")
            self.set_state("stopped", "Monitorizare oprită de utilizator")
        else:
            self.worker.enabled.set()
            self.btn.config(text="⏸  Oprește monitorizarea")
            self.last_q1_time = None
            self.set_state("wait", "Monitorizare pornită")

    def add_log(self, msg):
        line = f"{datetime.datetime.now():%Y-%m-%d %H:%M:%S}  {msg}"
        self.log.insert(0, line)
        try:
            with open(LOG_FILE, "a", encoding="utf-8") as f: f.write(line + "\n")
        except OSError:
            pass

    def set_state(self, st, msg=None):
        if st == self.state: return
        prev = self.state; self.state = st; self.since = datetime.datetime.now()
        color, title, sub = STATES[st]
        for w in (self.banner, self.title_lbl, self.sub_lbl): w.config(bg=color)
        self.title_lbl.config(text=title); self.sub_lbl.config(text=sub)
        self.rows["since"].config(text=f"{self.since:%d.%m.%Y %H:%M:%S}")
        self.add_log(msg or title)
        if st in ("battery", "lowbatt", "fail") or (st == "online" and prev in ("battery", "lowbatt")):
            self.alert()

    def alert(self):
        self.root.bell(); self.root.deiconify(); self.root.lift()
        self.root.attributes("-topmost", True); self.root.after(1500, lambda: self.root.attributes("-topmost", False))

    def show_q1(self, d):
        self.last_q1 = d; self.last_q1_time = time.time()
        pct, mode = battery_estimate(d["vbat"], self.rating.get("vbat_nom", 12.0), d["on_battery"])
        self.pct_lbl.config(text=f"{pct}%"); self.bar["value"] = pct
        self.pct_note.config(text={
            "float":     "plin – în priză, încărcătorul ține bateria la tensiune de întreținere",
            "charging":  "se încarcă – estimat din tensiune (corectată pentru încărcător)",
            "discharge": "pe baterie – estimat din tensiunea sub sarcină (scade mai repede la început)",
        }[mode])
        self.rows["vin"].config(text=f"{d['vin']:.1f} V")
        self.rows["vout"].config(text=f"{d['vout']:.1f} V")
        self.rows["vbat"].config(text=f"{d['vbat']:.2f} V")
        self.rows["load"].config(text=f"{d['load']} %")
        self.rows["freq"].config(text=f"{d['freq']:.1f} Hz")
        self.rows["temp"].config(text=f"{d['temp']:.1f} °C")
        self.rows["upd"].config(text=f"{datetime.datetime.now():%H:%M:%S}")
        if d["ups_fail"]: st, msg = "fail", "UPS-ul raportează defect"
        elif d["batt_low"]: st, msg = "lowbatt", f"Baterie descărcată ({d['vbat']:.1f} V)"
        elif d["on_battery"]: st, msg = "battery", f"Curent picat – UPS pe baterie ({d['vbat']:.1f} V)"
        else: st, msg = "online", f"Curent prezent – UPS în priză ({d['vin']:.0f} V)"
        self.set_state(st, msg)

    def pump(self):
        try:
            while True:
                kind, val = self.q.get_nowait()
                if kind == "conn":
                    if not val: self.set_state("nousb", "UPS deconectat de la USB")
                    else:
                        # perioada de gratie dupa (re)conectare: nu comparam cu date vechi
                        self.last_q1_time = time.time()
                        if self.state in ("nousb", "stopped", "stale"):
                            self.set_state("wait", "UPS conectat la USB")
                elif kind == "reopen":
                    self.last_q1_time = max(self.last_q1_time or 0, time.time() - STALE_SECONDS / 2)
                elif kind == "stopped":
                    pass
                elif kind == "q1" and self.worker.enabled.is_set():
                    self.show_q1(val)
                elif kind == "f":
                    self.rating = val
                    self.rows["rating"].config(text=f"{val['vnom']:.0f} V · {val['inom']:.0f} A · baterie {val['vbat_nom']:.0f} V · {val['fnom']:.0f} Hz")
                elif kind == "raw":
                    self.add_log(f"Răspuns UPS necunoscut: {val!r}")
        except queue.Empty:
            pass
        self.root.after(200, self.pump)

    def tick(self):
        if self.since:
            s = int((datetime.datetime.now() - self.since).total_seconds())
            self.rows["dur"].config(text=f"{s//3600:02d}:{s%3600//60:02d}:{s%60:02d}")
        if self.worker.enabled.is_set() and self.state not in ("nousb", "stopped"):
            ref = self.last_q1_time or (self.since.timestamp() if self.since else time.time())
            if time.time() - ref > STALE_SECONDS:
                self.set_state("stale", f"UPS nu a răspuns de {STALE_SECONDS} s")
        self.root.after(1000, self.tick)

if __name__ == "__main__":
    root = tk.Tk()
    App(root)
    root.mainloop()
