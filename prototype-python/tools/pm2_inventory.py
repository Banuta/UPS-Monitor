"""Inventory of the PowerManager II package (extracted with innoextract): drivers, binaries, versions, arch, signatures."""
import os, sys, pefile

root_dir = sys.argv[1]
rows, drivers = [], []
for root, _, files in os.walk(root_dir):
    for f in files:
        p = os.path.join(root, f)
        rel = os.path.relpath(p, root_dir).replace(os.sep, "/")
        ext = os.path.splitext(f)[1].lower().split("$")[0].split("#")[0]
        if ext in (".inf", ".sys", ".cat"):
            drivers.append(rel)
        if ext not in (".exe", ".dll", ".ocx", ".sys"):
            continue
        try:
            pe = pefile.PE(p, fast_load=True)
            pe.parse_data_directories(directories=[pefile.DIRECTORY_ENTRY["IMAGE_DIRECTORY_ENTRY_RESOURCE"]])
            arch = {0x14C: "x86", 0x8664: "x64", 0xAA64: "ARM64"}.get(pe.FILE_HEADER.Machine, hex(pe.FILE_HEADER.Machine))
            ver = desc = comp = ""
            for fi in getattr(pe, "FileInfo", []) or []:
                for e in fi:
                    for st in getattr(e, "StringTable", []):
                        d = {k.decode(errors="ignore"): v.decode(errors="ignore") for k, v in st.entries.items()}
                        ver = d.get("FileVersion", ver); desc = d.get("FileDescription", desc); comp = d.get("CompanyName", comp)
            signed = pe.OPTIONAL_HEADER.DATA_DIRECTORY[4].Size > 0
            rows.append((rel, arch, ver.strip().replace(" ", ""), desc.strip()[:38], comp.strip()[:28], "da" if signed else "nu", os.path.getsize(p)))
        except Exception as e:
            rows.append((rel, "eroare", str(e)[:30], "", "", "", 0))
print("INF/SYS/CAT:", drivers or "niciunul")
print("fisier | arhitectura | versiune | descriere | companie | semnat | bytes")
for r in sorted(rows):
    print(" | ".join(map(str, r)))
