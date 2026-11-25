"""Wait for the UPS USB device to be unplugged and plugged back, then immediately:
listen to every input report, SetBaud 2400, send Megatec Q1/F/I over UART and chip reads 01/02/03.
READ-ONLY: never sends control commands (0x0D-0x14, T, S, C, Q)."""
import ctypes, ctypes.wintypes as wt, threading, time, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ups_probe import find_paths, hexs, hid, k32

t0 = time.time()
def log(*a): print(f"[{time.time()-t0:6.2f}]", *a, flush=True)

log("Waiting for the UPS USB cable to be unplugged...")
while find_paths("0925", "1234"):
    if time.time() - t0 > 240: log("timeout: device never disappeared"); os._exit(1)
    time.sleep(0.2)
log("Device gone. Waiting for it to come back...")
while not find_paths("0925", "1234"):
    if time.time() - t0 > 300: log("timeout: device never came back"); os._exit(1)
    time.sleep(0.1)
path = find_paths("0925", "1234")[0]
log("Device back:", path)
hr = hw = None
for _ in range(50):
    hr = k32.CreateFileW(path, 0xC0000000, 3, None, 3, 0, None)
    hw = k32.CreateFileW(path, 0xC0000000, 3, None, 3, 0, None)
    if hr not in (None, wt.HANDLE(-1).value) and hw not in (None, wt.HANDLE(-1).value): break
    time.sleep(0.1)
log("Handles open")
uart = bytearray()

def reader():
    while True:
        b = (ctypes.c_ubyte * 65)(); n = wt.DWORD()
        if not k32.ReadFile(hr, b, 65, ctypes.byref(n), None):
            log("ReadFile ended, err", ctypes.get_last_error()); return
        p = bytes(b[1:n.value])
        if p[0] & 0x80:
            ln = p[0] & 0x3F; uart.extend(p[1:1+ln])
            log(f"RX UART len={ln} flags=0x{p[0]&0xC0:02X} data={p[1:1+ln]!r}   raw: {hexs(p[:8])}")
        else:
            log(f"RX CHIP: {hexs(p[:10])}")
threading.Thread(target=reader, daemon=True).start()

def report(payload, what):
    b = (ctypes.c_ubyte * 65)()
    for i, x in enumerate(payload): b[1 + i] = x
    n = wt.DWORD(); ok = k32.WriteFile(hw, b, 65, ctypes.byref(n), None)
    log(f"TX {what}: {hexs(payload)} ok={bool(ok)}")

log("Passive listen 5 s (no commands)..."); time.sleep(5)
report([0x80, 500000 // 2400], "SetBaud 2400"); time.sleep(1)
for rnd in range(3):
    for cmd in (b"Q1\r", b"F\r", b"I\r"):
        uart.clear(); report([0xA0 | len(cmd)] + list(cmd), f"UART {cmd!r}"); time.sleep(1.5)
        if uart: log(f"   UART reply so far: {bytes(uart)!r}")
    for c in (0x01, 0x02, 0x03):
        report([c, 0, 0, 0], f"chip read {c:02X}"); time.sleep(1.0)
log("Passive listen 10 s..."); time.sleep(10)
log("done"); os._exit(0)
