"""Q1 reply-rate test for a given VID/PID using the Richcomm/PM II HID-UART framing (read-only)."""
import ctypes, ctypes.wintypes as wt, threading, time, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ups_probe import find_paths, hexs, hid, k32
VID, PID = sys.argv[1], sys.argv[2]
t0=time.time()
def log(*a): print(f"[{time.time()-t0:6.2f}]", *a, flush=True)
path=find_paths(VID,PID)[0]
hr=k32.CreateFileW(path,0xC0000000,3,None,3,0,None); hw=k32.CreateFileW(path,0xC0000000,3,None,3,0,None)
got=threading.Event(); buf=bytearray(); lines=[]
def reader():
    global buf
    while True:
        b=(ctypes.c_ubyte*65)(); n=wt.DWORD()
        if not k32.ReadFile(hr,b,65,ctypes.byref(n),None): log("ReadFile err", ctypes.get_last_error()); return
        p=bytes(b[1:n.value])
        if p[0]&0x80:
            buf.extend(p[1:1+(p[0]&0x3F)])
            while b"\r" in buf:
                line,_,rest=bytes(buf).partition(b"\r"); buf=bytearray(rest); lines.append(line); got.set()
        else: log("RX chip", hexs(p[:10]))
threading.Thread(target=reader,daemon=True).start()
def tx(payload):
    b=(ctypes.c_ubyte*65)(); pad=os.urandom(64)
    for i in range(64): b[1+i]=pad[i]
    for i,x in enumerate(payload): b[1+i]=x
    n=wt.DWORD(); ok=k32.WriteFile(hw,b,65,ctypes.byref(n),None)
    return bool(ok), ctypes.get_last_error()
log("SetBaud", tx([0x80,0xD0])); time.sleep(0.3)
lats=[]; errs=[]
for i in range(15):
    got.clear(); ts=time.time(); ok,err=tx([0xA3]+list(b"Q1\r"))
    if not ok: errs.append(err)
    lats.append(round(time.time()-ts,2) if got.wait(4) else None)
    time.sleep(0.3)
log(f"Q1 ok {sum(x is not None for x in lats)}/15  lat {lats}  tx_errors {errs}")
for l in lines[:3]: log("  ", l)
os._exit(0)
