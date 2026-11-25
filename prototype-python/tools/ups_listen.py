"""Listen to the Richcomm UPS interface for ~120 s and log every change (read-only polls only)."""
import ctypes, ctypes.wintypes as wt, threading, time, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ups_probe import find_paths, hexs, hid, k32

DUR = float(sys.argv[1]) if len(sys.argv) > 1 else 120
t0 = time.time()
def log(*a): print(f"[{time.time()-t0:6.1f}s]", *a, flush=True)

path = find_paths("0925", "1234")[0]
h = k32.CreateFileW(path, 0xC0000000, 3, None, 3, 0, None)   # writes + GetInputReport
hr = k32.CreateFileW(path, 0xC0000000, 3, None, 3, 0, None)  # interrupt reads

def reader():
    while True:
        b = (ctypes.c_ubyte * 65)(); n = wt.DWORD()
        if not k32.ReadFile(hr, b, 65, ctypes.byref(n), None):
            log("ReadFile stopped, err", ctypes.get_last_error()); return
        log("INTERRUPT REPORT:", hexs(b[:n.value]))
threading.Thread(target=reader, daemon=True).start()

poll = (ctypes.c_ubyte * 65)(); poll[1:5] = [0x01, 0x00, 0x00, 0x30]
last = None
log("Listening... unplug the UPS from the wall now, wait ~10 s, plug it back.")
while time.time() - t0 < DUR:
    hid.HidD_SetOutputReport(h, poll, 65)
    b = (ctypes.c_ubyte * 65)()
    ok = hid.HidD_GetInputReport(h, b, 65)
    cur = hexs(b) if ok else f"<GetInputReport failed err={ctypes.get_last_error()}>"
    if cur != last:
        log("GetInputReport changed:" if last else "GetInputReport baseline:", cur)
        last = cur
    time.sleep(0.5)
log("Done.")
os._exit(0)
