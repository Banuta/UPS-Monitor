"""Megatec queries through the Richcomm USB->UART bridge (as RCUpsCom/RCUsbHidComm do).
TX report: 00 | 80 D0            -> set UART 2400 baud
TX report: 00 | A0+len | data... -> UART bytes
RX report: 00 | 80+len(flags) | data... -> UART bytes back
Only Q1, F, I (read-only queries) are sent."""
import ctypes, ctypes.wintypes as wt, threading, time, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ups_probe import find_paths, hexs, hid, k32

SAFE = {b"Q1\r", b"F\r", b"I\r"}
path = find_paths("0925", "1234")[0]
hw = k32.CreateFileW(path, 0xC0000000, 3, None, 3, 0, None)
hr = k32.CreateFileW(path, 0xC0000000, 3, None, 3, 0, None)
uart = bytearray(); lock = threading.Lock()

def reader():
    while True:
        b = (ctypes.c_ubyte * 65)(); n = wt.DWORD()
        if not k32.ReadFile(hr, b, 65, ctypes.byref(n), None): return
        p = bytes(b[1:n.value])
        if p[0] & 0x80:
            with lock: uart.extend(p[1:1 + (p[0] & 0x3F)])
        else:
            print("   chip reply:", hexs(p[:8]), flush=True)
threading.Thread(target=reader, daemon=True).start()

def report(payload):
    b = (ctypes.c_ubyte * 65)()
    for i, x in enumerate(payload): b[1 + i] = x
    n = wt.DWORD(); return bool(k32.WriteFile(hw, b, 65, ctypes.byref(n), None))

def query(cmd, wait=2.5):
    assert cmd in SAFE
    with lock: uart.clear()
    ok = report([0xA0 | len(cmd)] + list(cmd))
    end = time.time() + wait
    while time.time() < end:
        with lock:
            if b"\r" in uart: break
        time.sleep(0.05)
    with lock: data = bytes(uart)
    print(f"{cmd!r:8} sent={ok} -> {data!r}", flush=True)
    return data

print("SetBaud 2400:", report([0x80, 500000 // 2400]), flush=True)
time.sleep(0.5)
for _ in range(2):
    for c in (b"Q1\r", b"F\r", b"I\r"):
        query(c)
os._exit(0)
