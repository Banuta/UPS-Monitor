"""PM II init sequence: SetBaud, chip-ID handshake (40 + 63 random), then Q1 latency test."""
import ctypes, ctypes.wintypes as wt, threading, time, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ups_probe import find_paths, hexs, hid, k32
t0=time.time()
def log(*a): print(f"[{time.time()-t0:6.2f}]", *a, flush=True)
path=find_paths("0925","1234")[0]
hr=k32.CreateFileW(path,0xC0000000,3,None,3,0,None); hw=k32.CreateFileW(path,0xC0000000,3,None,3,0,None)
got=threading.Event(); buf=bytearray()
def reader():
    while True:
        b=(ctypes.c_ubyte*65)(); n=wt.DWORD()
        if not k32.ReadFile(hr,b,65,ctypes.byref(n),None): return
        p=bytes(b[1:n.value])
        if p[0]&0x80:
            buf.extend(p[1:1+(p[0]&0x3F)])
            if b"\r" in buf: got.set()
        else: log("RX CHIP:", hexs(p[:16]), "...")
threading.Thread(target=reader,daemon=True).start()
def tx(payload, rnd=True):
    b=(ctypes.c_ubyte*65)(); pad=os.urandom(64) if rnd else bytes(64)
    for i in range(64): b[1+i]=pad[i]
    for i,x in enumerate(payload): b[1+i]=x
    n=wt.DWORD(); return bool(k32.WriteFile(hw,b,65,ctypes.byref(n),None))
log("SetBaud", tx([0x80,0xD0])); time.sleep(0.3)
log("Handshake 40+63 random", tx([0x40]+list(os.urandom(63)))); time.sleep(1.5)
lats=[]
for i in range(10):
    buf.clear(); got.clear(); ts=time.time(); tx([0xA3]+list(b"Q1\r"))
    if got.wait(4): lats.append(round(time.time()-ts,2))
    else: lats.append(None)
    time.sleep(0.5)
log("Q1 latencies:", lats, " ok:", sum(x is not None for x in lats), "/10")
os._exit(0)
