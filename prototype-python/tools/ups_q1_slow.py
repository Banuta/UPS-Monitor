"""Megatec Q1 (read-only status) via Richcomm USB-UART, with long waits."""
import ctypes, ctypes.wintypes as wt, threading, time, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ups_probe import find_paths, hexs, hid, k32
t0=time.time()
def log(*a): print(f"[{time.time()-t0:6.2f}]", *a, flush=True)
path=find_paths("0925","1234")[0]
hr=k32.CreateFileW(path,0xC0000000,3,None,3,0,None); hw=k32.CreateFileW(path,0xC0000000,3,None,3,0,None)
def reader():
    while True:
        b=(ctypes.c_ubyte*65)(); n=wt.DWORD()
        if not k32.ReadFile(hr,b,65,ctypes.byref(n),None): return
        p=bytes(b[1:n.value])
        if p[0]&0x80: log(f"RX UART len={p[0]&0x3F} flags=0x{p[0]&0xC0:02X}: {p[1:1+(p[0]&0x3F)]!r}")
        else: log("RX CHIP:", hexs(p[:10]))
threading.Thread(target=reader,daemon=True).start()
def tx(payload,what):
    b=(ctypes.c_ubyte*65)()
    for i,x in enumerate(payload): b[1+i]=x
    n=wt.DWORD(); log(f"TX {what}: ok={bool(k32.WriteFile(hw,b,65,ctypes.byref(n),None))}")
tx([0x80,0xD0],"SetBaud 2400"); time.sleep(1)
for cmd in (b"Q1\r", b"Q1\r", b"F\r", b"Q1\r"):
    tx([0xA0|len(cmd)]+list(cmd), repr(cmd)); time.sleep(6)
log("done"); os._exit(0)
