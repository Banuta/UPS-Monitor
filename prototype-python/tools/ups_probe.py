"""Read-only probe of the UPS HID interface (VID 0925 / PID 1234) via Windows hid.dll."""
import ctypes, ctypes.wintypes as wt, sys, time, threading

hid = ctypes.WinDLL("hid.dll")
setupapi = ctypes.WinDLL("setupapi.dll")
k32 = ctypes.WinDLL("kernel32.dll", use_last_error=True)

class GUID(ctypes.Structure):
    _fields_ = [("Data1", wt.DWORD), ("Data2", wt.WORD), ("Data3", wt.WORD), ("Data4", ctypes.c_ubyte * 8)]

class SP_DEVICE_INTERFACE_DATA(ctypes.Structure):
    _fields_ = [("cbSize", wt.DWORD), ("InterfaceClassGuid", GUID), ("Flags", wt.DWORD), ("Reserved", ctypes.c_void_p)]

class HIDD_ATTRIBUTES(ctypes.Structure):
    _fields_ = [("Size", wt.ULONG), ("VendorID", wt.USHORT), ("ProductID", wt.USHORT), ("VersionNumber", wt.USHORT)]

class HIDP_CAPS(ctypes.Structure):
    _fields_ = [("Usage", wt.USHORT), ("UsagePage", wt.USHORT), ("InputReportByteLength", wt.USHORT),
                ("OutputReportByteLength", wt.USHORT), ("FeatureReportByteLength", wt.USHORT),
                ("Reserved", wt.USHORT * 17), ("NumberLinkCollectionNodes", wt.USHORT),
                ("NumberInputButtonCaps", wt.USHORT), ("NumberInputValueCaps", wt.USHORT),
                ("NumberInputDataIndices", wt.USHORT), ("NumberOutputButtonCaps", wt.USHORT),
                ("NumberOutputValueCaps", wt.USHORT), ("NumberOutputDataIndices", wt.USHORT),
                ("NumberFeatureButtonCaps", wt.USHORT), ("NumberFeatureValueCaps", wt.USHORT),
                ("NumberFeatureDataIndices", wt.USHORT)]

setupapi.SetupDiGetClassDevsW.restype = ctypes.c_void_p
setupapi.SetupDiGetClassDevsW.argtypes = [ctypes.POINTER(GUID), wt.LPCWSTR, wt.HWND, wt.DWORD]
setupapi.SetupDiEnumDeviceInterfaces.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.POINTER(GUID), wt.DWORD, ctypes.POINTER(SP_DEVICE_INTERFACE_DATA)]
setupapi.SetupDiGetDeviceInterfaceDetailW.argtypes = [ctypes.c_void_p, ctypes.POINTER(SP_DEVICE_INTERFACE_DATA), ctypes.c_void_p, wt.DWORD, ctypes.POINTER(wt.DWORD), ctypes.c_void_p]
k32.CreateFileW.restype = wt.HANDLE
k32.CreateFileW.argtypes = [wt.LPCWSTR, wt.DWORD, wt.DWORD, ctypes.c_void_p, wt.DWORD, wt.DWORD, wt.HANDLE]

def find_paths(vid, pid):
    g = GUID(); hid.HidD_GetHidGuid(ctypes.byref(g))
    h = setupapi.SetupDiGetClassDevsW(ctypes.byref(g), None, None, 0x12)  # PRESENT|DEVICEINTERFACE
    i, out = 0, []
    while True:
        d = SP_DEVICE_INTERFACE_DATA(); d.cbSize = ctypes.sizeof(d)
        if not setupapi.SetupDiEnumDeviceInterfaces(h, None, ctypes.byref(g), i, ctypes.byref(d)):
            break
        i += 1
        need = wt.DWORD()
        setupapi.SetupDiGetDeviceInterfaceDetailW(h, ctypes.byref(d), None, 0, ctypes.byref(need), None)
        buf = ctypes.create_string_buffer(need.value)
        ctypes.cast(buf, ctypes.POINTER(wt.DWORD))[0] = 8  # cbSize on x64
        if setupapi.SetupDiGetDeviceInterfaceDetailW(h, ctypes.byref(d), buf, need, None, None):
            path = ctypes.wstring_at(ctypes.addressof(buf) + 4)
            if f"vid_{vid}&pid_{pid}" in path.lower():
                out.append(path)
    return out

def hexs(b): return " ".join(f"{x:02X}" for x in b)

def main():
    paths = find_paths("0925", "1234")
    if not paths:
        print("UPS HID interface not found"); return
    for p in paths:
        print("Path:", p)
        hnd = k32.CreateFileW(p, 0xC0000000, 3, None, 3, 0, None)  # R/W, share R/W, OPEN_EXISTING
        if hnd in (None, wt.HANDLE(-1).value):
            hnd = k32.CreateFileW(p, 0, 3, None, 3, 0, None)
            print("  opened without R/W access (err", ctypes.get_last_error(), ")")
        attr = HIDD_ATTRIBUTES(); attr.Size = ctypes.sizeof(attr)
        hid.HidD_GetAttributes(hnd, ctypes.byref(attr))
        print(f"  VID={attr.VendorID:04X} PID={attr.ProductID:04X} Version={attr.VersionNumber:04X}")
        for name, fn in [("Manufacturer", hid.HidD_GetManufacturerString), ("Product", hid.HidD_GetProductString),
                         ("Serial", hid.HidD_GetSerialNumberString)]:
            s = ctypes.create_unicode_buffer(256)
            ok = fn(hnd, s, ctypes.sizeof(s))
            print(f"  {name}: {s.value!r}" if ok else f"  {name}: <none>")
        for idx in range(1, 8):
            s = ctypes.create_unicode_buffer(256)
            if hid.HidD_GetIndexedString(hnd, idx, s, ctypes.sizeof(s)) and s.value:
                print(f"  String[{idx}]: {s.value!r}")
        pp = ctypes.c_void_p()
        if hid.HidD_GetPreparsedData(hnd, ctypes.byref(pp)):
            caps = HIDP_CAPS(); hid.HidP_GetCaps(pp, ctypes.byref(caps)); hid.HidD_FreePreparsedData(pp)
            print(f"  UsagePage=0x{caps.UsagePage:04X} Usage=0x{caps.Usage:04X} "
                  f"InLen={caps.InputReportByteLength} OutLen={caps.OutputReportByteLength} FeatLen={caps.FeatureReportByteLength}")
            for rid in range(0, 4):
                if caps.FeatureReportByteLength:
                    b = (ctypes.c_ubyte * caps.FeatureReportByteLength)(); b[0] = rid
                    if hid.HidD_GetFeature(hnd, b, len(b)): print(f"  Feature[{rid}]: {hexs(b)}")
                if caps.InputReportByteLength:
                    b = (ctypes.c_ubyte * caps.InputReportByteLength)(); b[0] = rid
                    if hid.HidD_GetInputReport(hnd, b, len(b)): print(f"  GetInputReport[{rid}]: {hexs(b)}")
            # passively listen for interrupt input reports for a few seconds
            if caps.InputReportByteLength:
                got = []
                def reader():
                    for _ in range(10):
                        b = (ctypes.c_ubyte * caps.InputReportByteLength)(); n = wt.DWORD()
                        if not k32.ReadFile(hnd, b, len(b), ctypes.byref(n), None): break
                        got.append((time.time(), bytes(b[:n.value])))
                t = threading.Thread(target=reader, daemon=True); t.start(); t.join(6)
                print(f"  Listened 6 s: {len(got)} input report(s)")
                for ts, b in got: print("   ", hexs(b), "|", b)
        pass  # handle left open (pending read); process exits

if __name__ == "__main__":
    main(); import os; os._exit(0)
