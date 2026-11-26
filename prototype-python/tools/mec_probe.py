"""Read-only probe of a 0001:0000 'MEC0003' UPS: identity + Megatec queries via USB string descriptors
(Q1 = index 0x03, F = 0x0d, I = 0x0c). Never touches control indices (0x04-0x0b, 0x10+ shutdown)."""
import ctypes, ctypes.wintypes as wt, sys, os, time
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ups_probe import find_paths, hexs, hid, k32, HIDP_CAPS
SAFE = {0x03: "Q1 (status)", 0x0d: "F (rating)", 0x0c: "I (vendor info)"}
paths = find_paths("0001", "0000")
print("paths:", paths)
for p in paths:
    h = k32.CreateFileW(p, 0xC0000000, 3, None, 3, 0, None)
    for name, fn in [("Manufacturer", hid.HidD_GetManufacturerString), ("Product", hid.HidD_GetProductString), ("Serial", hid.HidD_GetSerialNumberString)]:
        s = ctypes.create_unicode_buffer(128); print(f"  {name}: {s.value!r}" if fn(h, s, ctypes.sizeof(s)) else f"  {name}: <none>")
    pp = ctypes.c_void_p(); hid.HidD_GetPreparsedData(h, ctypes.byref(pp)); c = HIDP_CAPS(); hid.HidP_GetCaps(pp, ctypes.byref(c))
    print(f"  UsagePage=0x{c.UsagePage:04X} Usage=0x{c.Usage:04X} In={c.InputReportByteLength} Out={c.OutputReportByteLength} Feat={c.FeatureReportByteLength}")
    for rnd in range(2):
        for idx, what in SAFE.items():
            s = ctypes.create_unicode_buffer(51)   # 102 bytes, as the vendor client uses
            t = time.time(); ok = hid.HidD_GetIndexedString(h, idx, s, ctypes.sizeof(s))
            print(f"  string[0x{idx:02X}] {what:16s} ok={bool(ok)} {time.time()-t:.2f}s -> {s.value!r}" + ("" if ok else f" err={ctypes.get_last_error()}"))
            time.sleep(0.3)
    k32.CloseHandle(h)
