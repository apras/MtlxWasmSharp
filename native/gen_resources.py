#!/usr/bin/env python3
"""Embed the MaterialX `libraries/` tree as a C byte blob + index.

Same pattern as UsdWasmSharp's gen_resources.py: resources are baked
into the module as C arrays (not --embed-file, which would pull in a
JS env import) and written into WASMFS by mx_init at startup.

Usage: gen_resources.py <libraries_dir> <out_header>
Guest paths are the paths relative to the parent of <libraries_dir>,
e.g. "libraries/stdlib/stdlib_defs.mtlx".
"""
import os
import sys

def main() -> int:
    lib_dir = os.path.abspath(sys.argv[1])
    out_path = sys.argv[2]
    parent = os.path.dirname(lib_dir)

    entries = []
    blob = bytearray()
    for root, _dirs, files in os.walk(lib_dir):
        for name in sorted(files):
            full = os.path.join(root, name)
            guest = os.path.relpath(full, parent).replace(os.sep, "/")
            with open(full, "rb") as fh:
                data = fh.read()
            entries.append((guest, len(blob), len(data)))
            blob.extend(data)
    entries.sort()

    with open(out_path, "w") as out:
        out.write("#pragma once\n#include <cstdint>\n\n")
        out.write("static const unsigned char kMxResourceBlob[] = {\n")
        for i in range(0, len(blob), 20):
            chunk = ", ".join("0x%02x" % b for b in blob[i:i + 20])
            out.write("    " + chunk + ",\n")
        out.write("};\n\n")
        out.write("struct MxResourceEntry { const char* path; uint32_t offset; uint32_t size; };\n")
        out.write("static const MxResourceEntry kMxResources[] = {\n")
        for guest, off, size in entries:
            out.write('    { "%s", %d, %d },\n' % (guest, off, size))
        out.write("};\n")
        out.write("static const int kMxResourceCount = %d;\n" % len(entries))
    print("embedded %d files, %d bytes -> %s" % (len(entries), len(blob), out_path))
    return 0

if __name__ == "__main__":
    sys.exit(main())
