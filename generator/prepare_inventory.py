#!/usr/bin/env python3
"""Prepare umbrella.h + targets.txt for the ClangSharp extractor.

Targets are the exported (MX_*_API) class definitions in the four
in-scope components, discovered by regex over the installed headers.
The extractor does the real semantic parse; this is only discovery.
"""
import os, re, sys
ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
INC = os.path.join(ROOT, os.environ.get("MX_INSTALL_DIR", "install-mtlx"), "include")
COMPONENTS = os.environ.get("MX_COMPONENTS",
    "MaterialXCore,MaterialXFormat,MaterialXGenShader,MaterialXGenGlsl").split(",")
pat = re.compile(r"(?:class|struct)\s+MX_(?:CORE|FORMAT|GENSHADER|GENGLSL|GENOSL|GENMDL|GENMSL|GENSLANG)_API\s+(\w+)")
headers, targets = [], {}
for comp in COMPONENTS:
    for dp, _dn, fs in os.walk(os.path.join(INC, comp)):
        for fn in sorted(fs):
            if not fn.endswith(".h") or fn == "Export.h":
                continue
            path = os.path.join(dp, fn)
            headers.append(path)
            text = open(path, encoding="utf-8", errors="ignore").read()
            for m in pat.finditer(text):
                targets.setdefault(m.group(1), path)
os.makedirs(os.path.join(ROOT, "generated"), exist_ok=True)
GEN_DIR = os.path.join(ROOT, "generated")
with open(os.path.join(GEN_DIR, "umbrella.h"), "w") as f:
    for h in sorted(headers):
        # Record paths relative to generated/ so the umbrella header
        # carries no machine-specific absolute paths.
        f.write(f'#include "{os.path.relpath(h, GEN_DIR)}"\n')
with open(os.path.join(ROOT, "generated", "targets.txt"), "w") as f:
    for name in sorted(targets):
        f.write(name + "\n")
print(f"headers={len(headers)} targets={len(targets)}")
for n in sorted(targets):
    print(n, os.path.relpath(targets[n], INC))
