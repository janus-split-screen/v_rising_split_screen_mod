#!/usr/bin/env python3
"""Who calls a method of the game: xrefs.py GameAssembly.dll methods.txt NAME_REGEX
methods.txt has "rva Class::Method" lines, written by the test harness from the running game."""
import re, struct, sys, bisect

dll, table, pattern = sys.argv[1:4]
rows = sorted((int(a, 16), n.strip()) for a, n in (l.split(" ", 1) for l in open(table, errors="replace")))
starts = [a for a, _ in rows]
data = open(dll, "rb").read()
pe = struct.unpack_from("<I", data, 0x3C)[0]
count, optional = struct.unpack_from("<H", data, pe + 6)[0], struct.unpack_from("<H", data, pe + 20)[0]
sections = [struct.unpack_from("<8sIIII", data, pe + 24 + optional + 40 * i) for i in range(count)]
targets = {a: n for a, n in rows if re.search(pattern, n)}
for a, n in targets.items(): print(f"target {a:x} {n}")
for name, vsize, va, rsize, raw in sections:
    if not name.startswith((b".text", b"il2cpp")): continue
    b = data[raw:raw + rsize]
    for found in re.finditer(b"[\xe8\xe9]", b):
        at = found.start()
        if at + 5 > len(b): break
        to = at + va + 5 + int.from_bytes(b[at + 1:at + 5], "little", signed=True)
        if to not in targets: continue
        src = at + va
        k = bisect.bisect_right(starts, src) - 1
        print("call" if b[at] == 0xE8 else "jump", f"{targets[to]} <- {rows[k][1]} +{src - rows[k][0]:x}")
