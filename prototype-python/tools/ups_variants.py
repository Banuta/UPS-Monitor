"""Compare send methods for Q1 reliability: zero padding vs random padding (as PM II), WriteFile vs HidD_SetOutputReport."""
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
threading.Thread(target=reader,daemon=True).start()
def mk(payload, rnd):
    b=(ctypes.c_ubyte*65)()
    pad=os.urandom(64) if rnd else bytes(64)
    for i in range(64): b[1+i]=pad[i]
    for i,x in enumerate(payload): b[1+i]=x
    return b
def tx(payload, rnd, method):
    b=mk(payload, rnd)
    if method=="write":
        n=wt.DWORD(); ok=k32.WriteFile(hw,b,65,ctypes.byref(n),None)
    else:
        ok=hid.HidD_SetOutputReport(hw,b,65)
    return bool(ok), ctypes.get_last_error()
tx([0x80,0xD0],False,"write"); time.sleep(0.5)
res={}
for name,rnd,method in [("zero+WriteFile",False,"write"),("random+WriteFile",True,"write"),("random+SetOutputReport",True,"setrep"),("zero+SetOutputReport",False,"setrep")]:
    okc=rep=0; lats=[]; errs=set()
    for i in range(6):
        buf.clear(); got.clear(); ts=time.time()
        ok,err=tx([0xA3]+list(b"Q1\r"),rnd,method); okc+=ok
        if not ok: errs.add(err)
        if got.wait(4): rep+=1; lats.append(round(time.time()-ts,2))
        time.sleep(0.3)
    log(f"{name:24s} tx_ok {okc}/6  replies {rep}/6  lat {lats}  errs {errs}")
os._exit(0)
