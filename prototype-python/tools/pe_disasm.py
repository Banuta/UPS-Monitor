"""Disassemble a PE DLL; annotate string refs and imports. Usage: dis.py <dll> [filter_substring]"""
import sys, re, pefile, capstone
path = sys.argv[1]
pe = pefile.PE(path)
base = pe.OPTIONAL_HEADER.ImageBase
imports = {}
for e in getattr(pe, "DIRECTORY_ENTRY_IMPORT", []):
    for i in e.imports:
        imports[i.address] = f"{e.dll.decode()}!{(i.name or str(i.ordinal).encode()).decode(errors='replace')}"
exports = {}
for e in getattr(getattr(pe, "DIRECTORY_ENTRY_EXPORT", None), "symbols", []) or []:
    exports[base + e.address] = (e.name or b"").decode()
data = pe.get_memory_mapped_image()
def cstr(va):
    off = va - base
    if 0 <= off < len(data):
        m = re.match(rb"[\x20-\x7e\r\n\t]{4,}", data[off:off+200])
        if m: return m.group(0).decode()
    return None
md = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_32)
for s in pe.sections:
    if not (s.Characteristics & 0x20000000): continue
    va = base + s.VirtualAddress
    code = s.get_data()
    for ins in md.disasm(code, va):
        if ins.address in exports: print(f"\n===== EXPORT {exports[ins.address]} @ {ins.address:08X}")
        note = ""
        for m in re.finditer(r"0x([0-9a-f]{6,8})", ins.op_str):
            v = int(m.group(1), 16)
            if v in imports: note += f"  ; {imports[v]}"
            else:
                st = cstr(v)
                if st: note += f"  ; \"{st[:70]}\""
        print(f"{ins.address:08X}: {ins.mnemonic:6s} {ins.op_str}{note}")
