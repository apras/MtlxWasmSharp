#!/usr/bin/env python3
"""Full-API generator for the typed C# layer over MaterialX WASM.

Adapted from the UsdWasmSharp generator approach (ClangSharp extractor
model -> C ABI shim + typed C# facade + coverage report), retargeted
at MaterialX's public headers (Core / Format / GenShader / GenGlsl).

Inputs:
  generated/model.json   - ClangSharp extractor model (see
                           prepare_inventory.py + generate.sh)
  install-mtlx/include   - MaterialX headers (alias + free-function
                           discovery by declaration scan)
Outputs (generated/):
  shim_generated.cpp     - one C ABI export per method/ctor/free
                           function, try/catch contained
  Generated.cs           - typed C# wrappers (handle objects, C#
                           inheritance mirrors the C++ single
                           inheritance chain over target classes)
  coverage.json          - generated/excluded counts with reasons
  exports.txt            - wasm export names for the build script

Conventions (same as UsdWasmSharp): handle-based objects, tagged-wire
arguments, pending-buffer results, C++ exceptions become error
returns (MxException on the C# side), C++ API is canon.
"""
from __future__ import annotations

import json
import os
import re
import sys
from collections import Counter, defaultdict

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
INC = os.path.join(ROOT, os.environ.get("MX_INSTALL_DIR", "install-mtlx"), "include")
GEN_DIR = os.path.join(ROOT, "generated")
COMPONENTS = os.environ.get(
    "MX_COMPONENTS",
    "MaterialXCore,MaterialXFormat,MaterialXGenShader,MaterialXGenGlsl").split(",")

# Namespace of the generated C# facade (root namespace of the library).
CS_NAMESPACE = "MtlxWasmSharp"

# ---------------------------------------------------------------- classes
# Value types mapped to C# structs (managed math, see MxTypes.cs).
VALUE_TYPES = {
    "Vector2": 2, "Vector3": 3, "Vector4": 4,
    "Color3": 3, "Color4": 4, "Matrix33": 9, "Matrix44": 16,
}
# Classes not surfaced as wrappers, with the reason.
EXCLUDED_CLASSES = {
    "Vector2": "value type mapped to a C# struct (managed math)",
    "Vector3": "value type mapped to a C# struct (managed math)",
    "Vector4": "value type mapped to a C# struct (managed math)",
    "Color3": "value type mapped to a C# struct (managed math)",
    "Color4": "value type mapped to a C# struct (managed math)",
    "Matrix33": "value type mapped to a C# struct (managed math)",
    "Matrix44": "value type mapped to a C# struct (managed math)",
    "Exception": "exception type; native exceptions surface as MxException",
    "ExceptionTypeError": "exception type; native exceptions surface as MxException",
    "ExceptionParseError": "exception type; native exceptions surface as MxException",
    "ExceptionFileMissing": "exception type; native exceptions surface as MxException",
    "ExceptionFoundCycle": "exception type; native exceptions surface as MxException",
    "ExceptionOrphanedElement": "exception type; native exceptions surface as MxException",
    "ExceptionShaderGenError": "exception type; native exceptions surface as MxException",
    "Edge": "operator-based graph iterator; traversal returns collections instead",
    "TreeIterator": "operator-based iterator; traversal returns collections instead",
    "GraphIterator": "operator-based iterator; traversal returns collections instead",
    "InheritanceIterator": "operator-based iterator; traversal returns collections instead",
    "ShaderGraphEdgeIterator": "operator-based iterator; traversal returns collections instead",
    "ScopedFloatFormatting": "RAII scope guard, not a host-side object",
    "ScopedSetVariableName": "RAII scope guard, not a host-side object",
    "ShaderPortFlag": "flag constants container with no callable API",
    "OcioColorManagementSystem": "guarded by MATERIALX_BUILD_OCIO, which is off in this build (OCIO not installed)",
}
# Polymorphic shared_ptr hierarchy roots (storage class per hierarchy).
ROOT_HEADS = ["Element", "Value", "GenUserData", "UnitConverter",
              "ColorManagementSystem", "ShaderGraphRefactor",
              "ShaderNodeImpl", "ShaderGenerator", "Syntax", "TypeSyntax",
              "ShaderNode", "ShaderPort", "HwResourceBindingContext"]

CS_KEYWORDS = {
    "abstract", "as", "base", "bool", "break", "byte", "case", "catch",
    "char", "checked", "class", "const", "continue", "decimal", "default",
    "delegate", "do", "double", "else", "enum", "event", "explicit",
    "extern", "false", "finally", "fixed", "float", "for", "foreach",
    "goto", "if", "implicit", "in", "int", "interface", "internal", "is",
    "lock", "long", "namespace", "new", "null", "object", "operator",
    "out", "override", "params", "private", "protected", "public",
    "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof",
    "stackalloc", "static", "string", "struct", "switch", "this", "throw",
    "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe",
    "ushort", "using", "virtual", "void", "volatile", "while",
}

PRIMITIVES = {
    "bool": ("bool", "Bool"),
    "int": ("int", "I32"), "int32_t": ("int", "I32"),
    "long": ("long", "I64"),
    "unsigned int": ("uint", "U32"), "uint32_t": ("uint", "U32"),
    "uint": ("uint", "U32"),
    "unsigned long": ("ulong", "U64"), "uint64_t": ("ulong", "U64"),
    "unsigned long long": ("ulong", "U64"),
    "size_t": ("ulong", "U64"), "std::size_t": ("ulong", "U64"),
    "int64_t": ("long", "I64"),
    "uint16_t": ("ushort", "U32"), "int16_t": ("short", "I32"),
    "uint8_t": ("byte", "U32"), "int8_t": ("sbyte", "I32"),
    "unsigned char": ("byte", "U32"),
    "float": ("float", "F32"), "double": ("double", "F64"),
    "char": ("char", "I32"),
}

# ---------------------------------------------------------------- model
def load_model():
    with open(os.path.join(GEN_DIR, "model.json")) as f:
        return json.load(f)

def load_targets():
    """name -> header path (from prepare_inventory.py's scan)."""
    targets = {}
    with open(os.path.join(GEN_DIR, "targets.txt")) as f:
        names = [ln.strip() for ln in f if ln.strip()]
    # Recompute the declaring file the same way prepare_inventory did.
    pat = re.compile(r"(?:class|struct)\s+MX_(?:CORE|FORMAT|GENSHADER|GENGLSL|GENOSL|GENMDL|GENMSL|GENSLANG)_API\s+(\w+)")
    for comp in COMPONENTS:
        for dp, _dn, fs in os.walk(os.path.join(INC, comp)):
            for fn in sorted(fs):
                if not fn.endswith(".h") or fn == "Export.h":
                    continue
                path = os.path.join(dp, fn)
                text = open(path, encoding="utf-8", errors="ignore").read()
                for m in pat.finditer(text):
                    targets.setdefault(m.group(1), path)
    return names, targets

def build_aliases():
    """Namespace-scope `using X = ...;` aliases from the headers."""
    aliases = {}
    for comp in COMPONENTS:
        for dp, _dn, fs in os.walk(os.path.join(INC, comp)):
            for fn in sorted(fs):
                if not fn.endswith(".h"):
                    continue
                path = os.path.join(dp, fn)
                for line in open(path, encoding="utf-8", errors="ignore"):
                    m = re.match(r"^using\s+(\w+)\s*=\s*(.+?);\s*$", line)
                    if m:
                        aliases.setdefault(m.group(1), m.group(2).strip())
    return aliases

ALIASES = build_aliases()

def resolve_alias(spelling, depth=0):
    """Substitute a bare alias name by its canonical spelling."""
    if depth > 6:
        return spelling
    s = spelling.strip()
    m = re.match(r"^(const\s+)?([A-Za-z_]\w*)\s*(&&?|\*)?$", s)
    if m and m.group(2) in ALIASES:
        canon = ALIASES[m.group(2)]
        out = (m.group(1) or "") + canon + (" " + m.group(3) if m.group(3) else "")
        return resolve_alias(out, depth + 1)
    return s

def base_name(spelling):
    s = spelling.strip()
    s = re.sub(r"^const\s+", "", s)
    s = s.rstrip("&* ").strip()
    if "<" in s:
        s = s[:s.index("<")]
    return s.split("::")[-1].strip()

def split_template_args(inner):
    parts, depth, cur = [], 0, ""
    for ch in inner:
        if ch == "<":
            depth += 1
        elif ch == ">":
            depth -= 1
        if ch == "," and depth == 0:
            parts.append(cur.strip()); cur = ""
        else:
            cur += ch
    if cur.strip():
        parts.append(cur.strip())
    return parts

# ------------------------------------------------------------- enum registry
ENUMS = {}        # (parent, name) -> {"cs":..., "members":[(name, value)]}
ENUM_BY_NAME = {} # name -> key

def scan_enums(node):
    if isinstance(node, dict):
        decl = node.get("decl")
        if isinstance(decl, dict) and decl.get("kind") == "enum":
            name = decl.get("spelling")
            parent = decl.get("parentSpelling") or ""
            members = decl.get("members")
            if name and (parent, name) not in ENUMS:
                cs = f"{parent}{name}" if parent else name
                ENUMS[(parent, name)] = {
                    "cs": cs,
                    "members": [(m["name"], m["value"]) for m in members]
                               if members else [],
                }
                ENUM_BY_NAME.setdefault(name, (parent, name))
        for v in node.values():
            scan_enums(v)
    elif isinstance(node, list):
        for v in node:
            scan_enums(v)



def fill_enum_members():
    """The extractor reports enum declarations without their
    enumerators; parse them from the headers. Enums whose members
    cannot be parsed are dropped (dependent methods are then
    excluded as unknown-type, with the reason visible)."""
    wanted = {name for (_parent, name) in ENUMS}
    found = {}
    for comp in COMPONENTS:
        for dp, _dn, fs in os.walk(os.path.join(INC, comp)):
            for fn in sorted(fs):
                if not fn.endswith(".h"):
                    continue
                text = open(os.path.join(dp, fn), encoding="utf-8",
                            errors="ignore").read()
                for mm in re.finditer(
                        r"enum\s+(?:class\s+)?(\w+)\s*\{([^}]*)\}",
                        text, re.S):
                    name = mm.group(1)
                    if name not in wanted or name in found:
                        continue
                    body = "\n".join(
                        l for l in mm.group(2).splitlines()
                        if not l.strip().startswith("#"))
                    members = []
                    byname = {}
                    val = -1
                    ok = True
                    for item in body.split(","):
                        item = item.strip()
                        if item:
                            # A comma item may span lines when #if/#else
                            # branches were stripped; the first line is
                            # the enumerator for this platform branch.
                            item = item.splitlines()[0].strip()
                        if not item or item.startswith("//"):
                            continue
                        if "=" in item:
                            nm, expr = [x.strip() for x in
                                        item.split("=", 1)]
                            if expr.lstrip("-").isdigit():
                                val = int(expr)
                            elif expr in byname:
                                val = byname[expr]
                            elif len(expr) == 3 and expr[0] == chr(39):
                                val = ord(expr[1])
                            else:
                                ok = False
                                break
                        else:
                            nm = item
                            val += 1
                        if not re.fullmatch(r"[A-Za-z_]\w*", nm):
                            ok = False
                            break
                        members.append((nm, val))
                        byname[nm] = val
                    if ok and members:
                        found[name] = members
    for key in list(ENUMS):
        _parent, name = key
        if ENUMS[key]["members"]:
            continue
        if name in found:
            ENUMS[key]["members"] = found[name]
        else:
            del ENUMS[key]
            if ENUM_BY_NAME.get(name) == key:
                del ENUM_BY_NAME[name]

# ------------------------------------------------------------- class model
class ClassInfo:
    def __init__(self, name, rec, header):
        self.name = name
        self.rec = rec
        self.header = header
        self.bases = [base_name(b["type"]["spelling"]) for b in rec["bases"]]
        self.traits = rec["traits"]
        self.methods = [m for m in rec["methods"]
                        if m["access"] == "PUBLIC" and not m.get("destructor")
                        and not m.get("isDeleted")]
        self.ctors = [c for c in rec["ctors"]
                      if c["access"] == "PUBLIC" and not c.get("isDeleted")
                      and not c.get("isCopy") and not c.get("isMove")]

RECORDS = {}   # name -> ClassInfo (all records in target components)
TARGETS = {}   # name -> ClassInfo (exported target classes only)

def build_classes(model, target_files):
    by_name = {}
    for _usr, rec in model["records"].items():
        f = rec["file"]
        if not os.path.isabs(f):
            # model.json records header paths relative to the repo root
            # (machine-independent); absolutize against this checkout.
            f = os.path.join(ROOT, f)
        if "/include/MaterialX" not in f:
            continue  # e.g. the std::exception record
        name = rec["name"]
        # Prefer the record whose file matches the target scan.
        if name in by_name and target_files.get(name) != f:
            continue
        by_name[name] = ClassInfo(name, rec, f)
    RECORDS.update(by_name)
    for name, path in target_files.items():
        if name in by_name:
            TARGETS[name] = by_name[name]
    return by_name

def ancestors(name, seen=None):
    """Transitive base-class names (records only), most-derived first."""
    out = []
    def walk(n):
        ci = RECORDS.get(n)
        if not ci:
            return
        for b in ci.bases:
            if b in RECORDS and b not in out:
                out.append(b)
                walk(b)
    walk(name)
    return out

def storage_root(name):
    if name in ROOT_HEADS:
        return name
    anc = ancestors(name)
    for head in ROOT_HEADS:
        if head in anc:
            return head
    return None

def has_ptr_alias(name):
    canon = ALIASES.get(name + "Ptr", "")
    canon = canon.replace("std::", "").replace("class ", "")
    return f"shared_ptr<{name}>" in canon

def storage_of(name):
    """(kind, mode): kind is the storage class name; mode root/shared/value."""
    root = storage_root(name)
    if root:
        return root, "root"
    if has_ptr_alias(name):
        return name, "shared"
    return name, "value"



def mark_elem_ptr(info, spelling):
    """vector<ShaderNode*> elements are raw (borrowed) pointers, not
    shared_ptr: flag them so encode/decode use the borrowed path."""
    if info is not None and info.get("kind") == "object" \
            and spelling.strip().rstrip("& ").endswith("*"):
        info = dict(info)
        info["elem_ptr"] = True
    return info

# ------------------------------------------------------------- classify
# Info keys: kind, cs (C# type), plus kind-specific data.
# kinds: void, prim, string, cstring, enum, struct, object, list, map,
#        set, pair
def classify(spelling, node=None, depth=0):
    """Classify a C++ type spelling. Returns (info, reason)."""
    if depth > 8:
        return None, "type nesting too deep"
    raw = spelling.strip()
    s = resolve_alias(raw)
    s = re.sub(r"\s+", " ", s)
    # Strip one level of pointer/reference for the core classification;
    # direction/constness is the param analyzer's business.
    core = re.sub(r"^const\s+", "", s).rstrip("&* ").strip()
    bn = base_name(core)

    if core == "void":
        return {"kind": "void", "cs": "void"}, None
    if core in PRIMITIVES:
        cs, wire = PRIMITIVES[core]
        return {"kind": "prim", "cs": cs, "wire": wire, "cpp": core}, None
    if core in ("string", "std::string"):
        return {"kind": "string", "cs": "string"}, None
    if core == "char" :
        return {"kind": "prim", "cs": "char", "wire": "I32", "cpp": "int32_t"}, None

    # Enum (via the model's declaration node)?
    if node is not None:
        decl = node.get("decl") if isinstance(node, dict) else None
        if isinstance(decl, dict) and decl.get("kind") == "enum":
            key = (decl.get("parentSpelling") or "", decl.get("spelling"))
            info = ENUMS.get(key)
            if info:
                parent, nm = key
                cppq = f"mx::{parent}::{nm}" if parent else f"mx::{nm}"
                return {"kind": "enum", "cs": info["cs"], "cpp": core,
                        "cppq": cppq}, None
    if bn in ENUM_BY_NAME:
        key = ENUM_BY_NAME[bn]
        info = ENUMS[key]
        parent, nm = key
        cppq = f"mx::{parent}::{nm}" if parent else f"mx::{nm}"
        return {"kind": "enum", "cs": info["cs"], "cpp": core,
                "cppq": cppq}, None

    if bn in VALUE_TYPES:
        return {"kind": "struct", "cs": bn, "cpp": bn,
                "n": VALUE_TYPES[bn]}, None

    # Templates.
    m = re.match(r"^(?:std::)?(vector|unordered_map|map|unordered_set|set|pair|tuple|array|function)\s*<(.+)>$", core)
    if m:
        tmpl, inner = m.group(1), m.group(2)
        args = split_template_args(inner)
        if tmpl == "vector":
            sub, reason = classify(args[0], None, depth + 1)
            if sub is None:
                return None, f"vector element: {reason}"
            sub = mark_elem_ptr(sub, args[0])
            return {"kind": "list", "cs": f"List<{sub['cs']}>",
                    "elem": sub, "cpp": core}, None
        if tmpl in ("unordered_map", "map"):
            k, kr = classify(args[0], None, depth + 1)
            v, vr = classify(args[1], None, depth + 1)
            if k is None or k["kind"] != "string":
                return None, "map with non-string key"
            if v is None:
                return None, f"map value: {vr}"
            v = mark_elem_ptr(v, args[1])
            return {"kind": "map", "cs": f"Dictionary<string, {v['cs']}>",
                    "elem": v, "cpp": core, "tmpl": tmpl}, None
        if tmpl in ("unordered_set", "set"):
            sub, reason = classify(args[0], None, depth + 1)
            if sub is None:
                return None, f"set element: {reason}"
            sub = mark_elem_ptr(sub, args[0])
            return {"kind": "set", "cs": f"List<{sub['cs']}>",
                    "elem": sub, "cpp": core, "tmpl": tmpl}, None
        if tmpl == "pair":
            a, ar = classify(args[0], None, depth + 1)
            b, br = classify(args[1], None, depth + 1)
            if a is None:
                return None, f"pair first: {ar}"
            if b is None:
                return None, f"pair second: {br}"
            return {"kind": "pair", "cs": f"({a['cs']}, {b['cs']})",
                    "a": a, "b": b, "cpp": core}, None
        if tmpl == "tuple":
            return None, "std::tuple"
        if tmpl == "array":
            return None, "std::array"
        if tmpl == "function":
            return None, "callback (std::function)"

    if "function<" in core or core.startswith("std::function"):
        return None, "callback (std::function)"
    if bn in ("istream", "ostream", "iostream"):
        return None, "stream type"
    if bn.endswith("Iterator") or bn == "Edge":
        return None, "native iterator type"
    if core in ("void *", "void"):
        return None, "void pointer"

    # shared_ptr<X> / shared_ptr<const X>
    m = re.match(r"^(?:std::)?shared_ptr<\s*(const\s+)?(?:class\s+)?([A-Za-z_][\w:]*)\s*>$", core)
    if m:
        cls = m.group(2).split("::")[-1]
        if cls in RECORDS:
            info = {"kind": "object", "cs": cls, "cls": cls}
            if m.group(1):
                info["pointee_const"] = True
            return info, None
        if cls in ALIASES:
            # shared_ptr to an alias (e.g. ShaderMetadataVecPtr is a
            # shared_ptr to a vector): classify the target, keeping
            # the shared_ptr wrapper for container targets.
            sub, sreason = classify(ALIASES[cls], None, depth + 1)
            if sub is not None and sub["kind"] in ("list", "set", "map"):
                sub = dict(sub)
                sub["shared_container"] = True
            return sub, sreason
        return None, f"shared_ptr to unknown class {cls}"

    # A record class (target or base-layer), by value/reference/pointer.
    if bn in RECORDS:
        if bn in EXCLUDED_CLASSES and bn not in VALUE_TYPES:
            return None, f"class {bn} is not surfaced ({EXCLUDED_CLASSES[bn]})"
        return {"kind": "object", "cs": bn, "cls": bn}, None
    if bn in VALUE_TYPES:
        return {"kind": "struct", "cs": bn, "cpp": bn, "n": VALUE_TYPES[bn]}, None
    return None, f"unknown type '{spelling}'"

def is_const_qualified(spelling):
    return spelling.strip().startswith("const ")

def ptr_or_ref(spelling):
    s = spelling.strip()
    if s.endswith("&&"):
        return "rref"
    if s.endswith("&"):
        return "ref"
    if s.endswith("*"):
        return "ptr"
    return "value"

# ------------------------------------------------------------- C++ side
def cpp_type_of(info):
    """The C++ local-variable type for a decoded value."""
    if info.get("shared_container"):
        inner = dict(info)
        del inner["shared_container"]
        return f"std::shared_ptr<{cpp_type_of(inner)}>"
    k = info["kind"]
    if k == "prim":
        if info.get("cpp"):
            return info["cpp"]
        return {"bool": "bool", "int": "int", "long": "int64_t",
                "uint": "uint32_t", "ulong": "uint64_t",
                "ushort": "uint16_t", "short": "int16_t",
                "byte": "uint8_t", "sbyte": "int8_t",
                "float": "float", "double": "double",
                "char": "char"}[info["cs"]]
    if k == "string":
        return "std::string"
    if k == "enum":
        return info["cppq"]
    if k == "struct":
        return f"mx::{info['cpp']}"
    if k == "object":
        return f"mx::{info['cls']}"
    if k == "list":
        return f"std::vector<{cpp_storage_of(info['elem'])}>"
    if k == "map":
        return f"std::{info.get('tmpl', 'unordered_map')}<std::string, {cpp_storage_of(info['elem'])}>"
    if k == "set":
        return f"std::{info.get('tmpl', 'unordered_set')}<{cpp_storage_of(info['elem'])}>"
    if k == "pair":
        return (f"std::pair<{cpp_storage_of(info['a'])}, "
                f"{cpp_storage_of(info['b'])}>")
    return "void"

def cpp_storage_of(info):
    """Element type inside a C++ container."""
    if info["kind"] == "object":
        if info.get("elem_ptr"):
            return f"mx::{info['cls']}*"
        _kind, mode = storage_of(info["cls"])
        if mode == "value":
            return f"mx::{info['cls']}"
        if info.get("pointee_const"):
            return f"std::shared_ptr<const mx::{info['cls']}>"
        return f"std::shared_ptr<mx::{info['cls']}>"
    return cpp_type_of(info)

NONPOLYMORPHIC_ROOTS = {"ShaderPort"}


def cpp_retrieve(cls, var):
    """Statements producing std::shared_ptr<mx::cls> in `var` from a handle expr."""
    kind, mode = storage_of(cls)
    cast = ("static_pointer_cast" if kind in NONPOLYMORPHIC_ROOTS
            else "dynamic_pointer_cast")
    if mode == "root":
        if kind == cls:
            return (f"auto {var} = mxGetHandle<mx::{cls}>(__h, \"{kind}\");\n"
                    f"        if (__h && !{var}) return mxFail(\"bad {cls} handle\");")
        return (f"auto __root_{var} = mxGetHandle<mx::{kind}>(__h, \"{kind}\");\n"
                f"        auto {var} = __root_{var} ? std::{cast}<mx::{cls}>(__root_{var}) : nullptr;\n"
                f"        if (__h && !{var}) return mxFail(\"bad {cls} handle\");")
    return (f"auto {var} = mxGetHandle<mx::{cls}>(__h, \"{kind}\");\n"
            f"        if (__h && !{var}) return mxFail(\"bad {cls} handle\");")

def cpp_store(info, expr, owner_expr=None):
    """Statement(s) encoding an object result into writer w via handle."""
    cls = info["cls"]
    kind, mode = storage_of(cls)
    if info.get("pointee_const") and mode != "value":
        expr = f"std::const_pointer_cast<mx::{cls}>({expr})"
    if mode == "root":
        return (f"mxEncHandle(w, {expr} ? mxAddHandle<mx::{kind}>(\"{kind}\", "
                f"std::static_pointer_cast<mx::{kind}>({expr})) : 0);")
    return f"mxEncHandle(w, mxAddHandle<mx::{cls}>(\"{kind}\", {expr}));"

def cpp_encode(info, expr):
    """C++ statement encoding `expr` (of info's type) into writer w."""
    if info.get("shared_container"):
        inner = dict(info)
        del inner["shared_container"]
        return cpp_encode(inner, f"(*{expr})")
    k = info["kind"]
    if k == "void":
        return "mxEncNone(w);"
    if k == "prim":
        return {"Bool": f"mxEncBool(w, {expr});",
                "I32": f"mxEncI32(w, static_cast<int32_t>({expr}));",
                "I64": f"mxEncI64(w, static_cast<int64_t>({expr}));",
                "U32": f"mxEncU32(w, static_cast<uint32_t>({expr}));",
                "U64": f"mxEncU64(w, static_cast<uint64_t>({expr}));",
                "F32": f"mxEncF32(w, {expr});",
                "F64": f"mxEncF64(w, {expr});"}[info["wire"]]
    if k == "string":
        return f"mxEncStr(w, {expr});"
    if k == "enum":
        return f"mxEncI64(w, static_cast<int64_t>({expr}));"
    if k == "struct":
        return f"mxEncFloatArray(w, {expr}, {info['n']});"
    if k == "object":
        _kind, mode = storage_of(info["cls"])
        if info.get("elem_ptr"):
            owner = "self ? (g_mxTable.count(self) ? g_mxTable[self].ptr : std::shared_ptr<void>()) : std::shared_ptr<void>()"
            return (f"mxEncHandle(w, {expr} ? mxAddBorrowed<mx::{_kind}>"
                    f"(\"{_kind}\", const_cast<mx::{_kind}*>(static_cast<const mx::{_kind}*>({expr})), {owner}) : 0);")
        if mode == "value":
            return (f"mxEncHandle(w, mxAddHandle<mx::{info['cls']}>"
                    f"(\"{_kind}\", std::make_shared<mx::{info['cls']}>({expr})));")
        return cpp_store(info, expr)
    if k == "list":
        e = info["elem"]
        return (f"{{ w.u8(MxList); w.pod<uint32_t>(static_cast<uint32_t>({expr}.size())); "
                f"for (const auto& __e : {expr}) {{ {cpp_encode(e, '__e')} }} }}")
    if k == "set":
        e = info["elem"]
        return (f"{{ w.u8(MxList); w.pod<uint32_t>(static_cast<uint32_t>({expr}.size())); "
                f"for (const auto& __e : {expr}) {{ {cpp_encode(e, '__e')} }} }}")
    if k == "map":
        e = info["elem"]
        return (f"{{ w.u8(MxMap); w.pod<uint32_t>(static_cast<uint32_t>({expr}.size())); "
                f"for (const auto& __kv : {expr}) {{ w.str(__kv.first); {cpp_encode(e, '__kv.second')} }} }}")
    if k == "pair":
        return (f"{{ {cpp_encode(info['a'], f'({expr}).first')} "
                f"{cpp_encode(info['b'], f'({expr}).second')} }}")
    return "mxEncNone(w);"

def cpp_decode_storage(info, var):
    """Decode into a variable of cpp_storage_of(info) type."""
    if info["kind"] == "object":
        _kind, mode = storage_of(info["cls"])
        if info.get("elem_ptr"):
            return (cpp_decode(info, var + "_sp") + "\n        "
                    f"mx::{info['cls']}* {var} = {var}_sp ? {var}_sp.get() : nullptr;")
        if mode == "value":
            return (cpp_decode(info, var + "_sp") + "\n        "
                    f"mx::{info['cls']} {var} = *{var}_sp;")
    return cpp_decode(info, var)

def cpp_decode(info, var):
    """C++ statements decoding a value of info's type into `var`."""
    if info.get("shared_container"):
        inner = dict(info)
        del inner["shared_container"]
        plain = cpp_type_of(inner)
        return (cpp_decode(inner, var + "_tmp") + "\n        "
                + f"std::shared_ptr<{plain}> {var} = "
                  f"std::make_shared<{plain}>({var}_tmp);")
    k = info["kind"]
    if k == "prim":
        fn = {"Bool": "mxDecBool", "I32": "mxDecI32", "I64": "mxDecI64",
              "U32": "mxDecU32", "U64": "mxDecU64", "F32": "mxDecF32",
              "F64": "mxDecF64"}[info["wire"]]
        return f"{cpp_type_of(info)} {var} = {fn}(r);"
    if k == "string":
        return f"std::string {var} = mxDecStr(r);"
    if k == "enum":
        return f"{info['cppq']} {var} = static_cast<{info['cppq']}>(mxDecI64(r));"
    if k == "struct":
        return f"mx::{info['cpp']} {var} = mxDecFloatArray<mx::{info['cpp']}>(r, {info['n']});"
    if k == "object":
        cls = info["cls"]
        kind, mode = storage_of(cls)
        return (f"int __h_{var} = r.handle();\n        "
                + cpp_retrieve(cls, var).replace("__h", f"__h_{var}")
                + f"\n        (void){var};")
    if k == "list":
        e = info["elem"]
        return (f"{cpp_type_of(info)} {var};\n        "
                f"{{ if (r.u8() != MxList) throw std::runtime_error(\"wire: expected list\"); "
                f"uint32_t __n = r.pod<uint32_t>(); {var}.reserve(__n); "
                f"for (uint32_t __i = 0; __i < __n; __i++) {{ "
                + cpp_decode_storage(e, "__e")
                + f" {var}.push_back(__e); }} }}")
    if k == "set":
        e = info["elem"]
        return (f"{cpp_type_of(info)} {var};\n        "
                f"{{ if (r.u8() != MxList) throw std::runtime_error(\"wire: expected list\"); "
                f"uint32_t __n = r.pod<uint32_t>(); "
                f"for (uint32_t __i = 0; __i < __n; __i++) {{ "
                + cpp_decode_storage(e, "__e")
                + f" {var}.insert(__e); }} }}")
    if k == "map":
        e = info["elem"]
        return (f"{cpp_type_of(info)} {var};\n        "
                f"{{ if (r.u8() != MxMap) throw std::runtime_error(\"wire: expected map\"); "
                f"uint32_t __n = r.pod<uint32_t>(); "
                f"for (uint32_t __i = 0; __i < __n; __i++) {{ std::string __k = r.str(); "
                + cpp_decode_storage(e, "__e")
                + f" {var}[__k] = __e; }} }}")
    if k == "pair":
        return (f"{cpp_type_of(info)} {var};\n        "
                + cpp_decode_storage(info["a"], "__pa")
                + f"\n        " + cpp_decode_storage(info["b"], "__pb")
                + f"\n        {var} = {{" + "__pa, __pb" + "};")
    return ""

# ------------------------------------------------------------- C# side
def cs_write(info, var):
    k = info["kind"]
    if k == "prim":
        return {"Bool": f"__w.WriteBool({var});", "I32": f"__w.WriteInt({var});",
                "I64": f"__w.WriteLong({var});", "U32": f"__w.WriteUInt({var});",
                "U64": f"__w.WriteULong({var});", "F32": f"__w.WriteFloat({var});",
                "F64": f"__w.WriteDouble({var});"}[info["wire"]] \
            if info["cs"] != "char" else f"__w.WriteInt({var});"
    if k == "string":
        return f"__w.WriteString({var});"
    if k == "enum":
        return f"__w.WriteLong((long){var});"
    if k == "struct":
        return f"__w.WriteFloatArray({var}.ToArray());"
    if k == "object":
        return f"__w.WriteHandle({var});"
    if k == "list":
        return f"__w.WriteList({var}, __e => {{ {cs_write(info['elem'], '__e')} }});"
    if k == "set":
        return f"__w.WriteList({var}, __e => {{ {cs_write(info['elem'], '__e')} }});"
    if k == "map":
        return (f"__w.WriteMap({var}, __v => {{ {cs_write(info['elem'], '__v')} }});")
    if k == "pair":
        return (f"{{ {cs_write(info['a'], var + '.Item1')} "
                f"{cs_write(info['b'], var + '.Item2')} }}")
    return "__w.WriteNone();"

def cs_read(info):
    k = info["kind"]
    if k == "void":
        return "__r.ReadNone();"
    if k == "prim":
        return {"bool": "__r.ReadBool()", "int": "__r.ReadInt()",
                "long": "__r.ReadLong()", "uint": "__r.ReadUInt()",
                "ulong": "__r.ReadULong()", "ushort": "(ushort)__r.ReadUInt()",
                "short": "(short)__r.ReadInt()", "byte": "(byte)__r.ReadUInt()",
                "sbyte": "(sbyte)__r.ReadInt()", "float": "__r.ReadFloat()",
                "double": "__r.ReadDouble()", "char": "(char)__r.ReadInt()"}[info["cs"]]
    if k == "string":
        return "__r.ReadString()"
    if k == "enum":
        return f"({info['cs']})__r.ReadLong()"
    if k == "struct":
        return f"{info['cs']}.FromArray(__r.ReadFloatArray())"
    if k == "object":
        return f"MxHandleObject.Wrap(__r.ReadHandle(), __h => new {info['cs']}(__h))"
    if k in ("list", "set"):
        if info["elem"]["kind"] == "object":
            return (f"__r.ReadList(() => {cs_read(info['elem'])})"
                    f".OfType<{info['elem']['cs']}>().ToList()")
        return f"__r.ReadList(() => {cs_read(info['elem'])})"
    if k == "map":
        if info["elem"]["kind"] == "object":
            return (f"__r.ReadMap(() => {cs_read(info['elem'])})"
                    f".Where(__kv => __kv.Value != null)"
                    f".ToDictionary(__kv => __kv.Key, __kv => __kv.Value!)")
        return f"__r.ReadMap(() => {cs_read(info['elem'])})"
    if k == "pair":
        return f"({cs_read(info['a'])}, {cs_read(info['b'])})"
    return "__r.ReadNone()"

def cs_param_name(name, i):
    n = name if name else f"arg{i}"
    n = re.sub(r"\W", "_", n)
    if n in CS_KEYWORDS:
        n = "@" + n
    return n[0].lower() + n[1:] if n and n[0].isupper() else n

def cs_method_name(name):
    if not name:
        return name
    out = name[0].upper() + name[1:]
    return out

# ------------------------------------------------------------- params
class Param:
    def __init__(self, raw, i):
        self.name = raw.get("name") or f"arg{i}"
        self.spelling = raw["type"]["spelling"]
        self.node = raw["type"]
        self.has_default = bool(raw.get("hasDefault"))
        self.info = None
        self.direction = "in"     # in | out | inout
        self.reason = None
        self.analyze()

    def analyze(self):
        s = self.spelling.strip()
        form = ptr_or_ref(s)
        const = is_const_qualified(s)
        if form == "ptr" and not const:
            self.direction = "out" if self.has_default else "inout"
        elif form == "ref" and not const:
            self.direction = "inout"
        self.form = form
        info, reason = classify(s, self.node)
        if info is None:
            self.reason = reason
            return
        if info["kind"] == "void":
            self.reason = "void parameter"
            return
        # const char* is a string input; char* with default is an out
        # buffer in C, which we do not support.
        if form == "ptr" and info["kind"] == "prim" and info["cs"] == "char":
            if self.direction == "in":
                self.info = {"kind": "string", "cs": "string"}
                return
            self.reason = "char* buffer parameter"
            return
        if form == "ptr" and const and info["kind"] == "string":
            self.reason = "const char* parameter is not a string input here"
            return
        self.info = info
        base = base_name(s)
        self.ptr_to_shared = ("shared_ptr" in s) or base.endswith("Ptr")
        if info["kind"] == "object" and form == "ptr" \
                and not self.ptr_to_shared:
            # A raw Cls* parameter is an input (often optional); the
            # callee cannot reseat our shared_ptr through it.
            self.direction = "in"

    @property
    def cs_type(self):
        t = self.info["cs"]
        if self.info["kind"] == "object":
            t = t + "?"
        if self.direction == "out":
            return f"out {t}"
        if self.direction == "inout":
            return f"ref {t}"
        return t

    def cpp_arg(self, var):
        """The C++ expression to pass for this parameter."""
        info = self.info
        form = self.form
        if info["kind"] == "object":
            _kind, mode = storage_of(info["cls"])
            if mode == "value":
                if form == "ptr":
                    return f"{var}.get()"
                return f"*{var}"
            if form == "ptr":
                if getattr(self, "ptr_to_shared", False):
                    return f"&{var}"
                return f"{var}.get()"
            if getattr(self, "ptr_to_shared", False):
                return var  # shared_ptr by value or by reference
            if form in ("ref", "rref"):
                return f"*{var}"
            return var  # shared_ptr by value
        if info["kind"] == "string" and form == "ptr":
            return f"{var}.c_str()"
        if form == "ptr":
            return f"&{var}"
        return var

# ------------------------------------------------------------- emission
EXPORTS = []
COVERAGE = Counter()
EXCLUDED = []          # {class, method, reason}
ENUMS_USED = set()

def note_excluded(cls, method, reason):
    EXCLUDED.append({"class": cls, "method": method, "reason": reason})
    COVERAGE["methods_excluded"] += 1

def arity_variants(params):
    """Full arity plus prefixes where all remaining params default."""
    variants = [len(params)]
    n = len(params)
    k = n
    while k > 0 and params[k - 1].has_default:
        k -= 1
        variants.append(k)
    return variants

def emit_cpp_call(owner_cls, name, params, ret_info, is_static, variant_n,
                  call_prefix, export_idx=None):
    """Emit one C ABI export. call_prefix builds the invocation target:
    for methods it is '__obj->' or 'mx::Cls::'; for free functions ''.
    variant_n selects the arity variant (params[:variant_n]); the
    export name carries export_idx (a per-class counter), NOT the
    variant number."""
    export = f"mxgen_{owner_cls}_{name}_{variant_n if export_idx is None else export_idx}"
    EXPORTS.append(export)
    lines = []
    lines.append(f'extern "C" int {export}(int self, const uint8_t* in, int inLen, uint8_t* out, int outCap) {{')
    lines.append("    try {")
    lines.append("        MxReader r; r.p = in; r.len = static_cast<size_t>(inLen);")
    if not is_static:
        lines.append("        " + cpp_retrieve(owner_cls, "__obj").replace("__h", "self"))
    use_params = params[:variant_n]
    call_args = []
    outs = []
    for i, p in enumerate(use_params):
        var = f"a{i}"
        if p.direction == "out":
            # Default-constructed local; pointer params pass &local.
            if p.info["kind"] == "object" and storage_of(p.info["cls"])[1] == "value":
                lines.append(f"        mx::{p.info['cls']} {var}{{}};")
                call_args.append(f"&{var}" if p.form == "ptr" else var)
            elif p.info["kind"] == "object":
                lines.append(f"        std::shared_ptr<mx::{p.info['cls']}> {var};")
                call_args.append(f"&{var}" if p.form == "ptr" else var)
            else:
                lines.append(f"        {cpp_type_of(p.info)} {var}{{}};")
                call_args.append(f"&{var}" if p.form == "ptr" else var)
            outs.append((p, var))
        else:
            lines.append("        " + cpp_decode(p.info, var))
            call_args.append(p.cpp_arg(var))
            if p.direction == "inout":
                outs.append((p, var))
    invoke_args = ", ".join(call_args)
    if ret_info["kind"] == "void":
        lines.append(f"        {call_prefix}{name}({invoke_args});")
        lines.append("        MxWriter w; mxEncNone(w);")
    else:
        lines.append(f"        decltype(auto) __res = {call_prefix}{name}({invoke_args});")
        lines.append("        MxWriter w;")
        # Reference/pointer returns of objects are borrowed from self.
        if ret_info["kind"] == "object" and ret_info.get("borrowed"):
            cls = ret_info["cls"]
            kind, mode = storage_of(cls)
            if mode == "value":
                if ret_info.get("is_ptr"):
                    lines.append(f"        mxEncHandle(w, __res ? mxAddHandle<mx::{cls}>(\"{kind}\", std::make_shared<mx::{cls}>(*__res)) : 0);")
                else:
                    lines.append(f"        mxEncHandle(w, mxAddHandle<mx::{cls}>(\"{kind}\", std::make_shared<mx::{cls}>(__res)));")
            else:
                owner = "self ? g_mxTable.count(self) ? g_mxTable[self].ptr : std::shared_ptr<void>() : std::shared_ptr<void>()"
                ptr_expr = "__res" if ret_info.get("is_ptr") else "&__res"
                lines.append(f"        mxEncHandle(w, mxAddBorrowed<mx::{kind}>(\"{kind}\", const_cast<mx::{kind}*>(static_cast<const mx::{kind}*>({ptr_expr})), {owner}));")
        else:
            lines.append("        " + cpp_encode(ret_info, "__res"))
    for p, var in outs:
        if p.info["kind"] == "object":
            _kind, _mode = storage_of(p.info["cls"])
            if _mode == "value" and p.form == "ptr" and not getattr(p, "ptr_to_shared", False):
                lines.append("        " + f"mxEncHandle(w, mxAddHandle<mx::{p.info['cls']}>(\"{_kind}\", std::make_shared<mx::{p.info['cls']}>({var})));")
            else:
                lines.append("        " + cpp_store(p.info, var))
        else:
            lines.append("        " + cpp_encode(p.info, var))
    lines.append("        return mxFinish(w, out, outCap);")
    lines.append("    } catch (const std::exception& e) { return mxFail(e.what()); }")
    lines.append(f'    catch (...) {{ return mxFail("unknown C++ exception in {owner_cls}.{name}"); }}')
    lines.append("}")
    return "\n".join(lines)

def analyze_method(owner_cls, m, is_ctor=False):
    """Returns (params, ret_info, reason)."""
    params = []
    for i, raw in enumerate(m["params"]):
        p = Param(raw, i)
        if p.reason:
            return None, None, f"parameter '{p.name}': {p.reason}"
        params.append(p)
    if is_ctor:
        return params, {"kind": "object", "cs": owner_cls, "cls": owner_cls}, None
    ret_spelling = m["resultType"]["spelling"] if m.get("resultType") else "void"
    if base_name(ret_spelling) == "char" and "*" in ret_spelling:
        return params, {"kind": "string", "cs": "string"}, None
    ret, reason = classify(ret_spelling, m.get("resultType"))
    if ret is None:
        return None, None, f"return: {reason}"
    form = ptr_or_ref(ret_spelling)
    if ret["kind"] == "object" and form in ("ref", "ptr"):
        ret = dict(ret)
        ret["borrowed"] = True
        ret["is_ptr"] = form == "ptr"
    if ret["kind"] not in ("object",) and form == "ptr" and ret["kind"] != "string":
        return None, None, "return: pointer to non-object type"
    return params, ret, None

def emit_cs_method(owner_cls, name, params, ret_info, is_static, variant_n,
                   is_ctor=False):
    export = f"mxgen_{owner_cls}_{name}_{variant_n}"
    use_params = params[:variant_n]
    cs_name = "New" if is_ctor else cs_method_name(name)
    sig_params = ", ".join(
        f"{p.cs_type} {cs_param_name(p.name, i)}"
        for i, p in enumerate(use_params))
    if is_ctor:
        ret_cs = owner_cls
    elif ret_info["kind"] == "void":
        ret_cs = "void"
    elif ret_info["kind"] == "object":
        ret_cs = ret_info["cs"] + "?"
    else:
        ret_cs = ret_info["cs"]
    lines = []
    static_kw = "static " if (is_static or is_ctor) else ""
    lines.append(f"    public {static_kw}{ret_cs} {cs_name}({sig_params})")
    lines.append("    {")
    lines.append("        lock (MxRuntime.Gate)")
    lines.append("        {")
    if not (is_static or is_ctor):
        lines.append("            ThrowIfDisposed();")
    lines.append("            var __w = new WireWriter();")
    for i, p in enumerate(use_params):
        if p.direction == "out":
            continue
        lines.append("            " + cs_write(p.info, cs_param_name(p.name, i)))
    self_expr = "0" if (is_static or is_ctor) else "Handle"
    lines.append(f"            var __r = MxRuntime.Call(\"{export}\", {self_expr}, __w.ToArray());")
    result_var = None
    if is_ctor:
        lines.append(f"            var __result = new {owner_cls}(__r.ReadHandle());")
        result_var = "__result"
    elif ret_info["kind"] == "void":
        lines.append("            __r.ReadNone();")
    else:
        lines.append(f"            var __result = {cs_read(ret_info)};")
        result_var = "__result"
    for i, p in enumerate(use_params):
        if p.direction in ("out", "inout"):
            lines.append(f"            {cs_param_name(p.name, i)} = {cs_read(p.info)};")
    if result_var:
        lines.append(f"            return {result_var};")
    lines.append("        }")
    lines.append("    }")
    return "\n".join(lines)



def cs_variant_sig(cs_name, params, vn):
    return cs_name + "(" + ", ".join(
        p.cs_type for p in params[:vn]) + ")"

# ------------------------------------------------------------- classes
def collect_class_methods(ci):
    """Own methods + methods of non-target intermediate bases, deduped."""
    seen = {}
    order = []
    def add(rec_ci, own):
        for m in rec_ci.methods:
            if m["name"].startswith("operator") or not m["name"]:
                continue
            key = (m["name"], tuple(p["type"]["spelling"] for p in m["params"]))
            if key not in seen:
                seen[key] = m
                order.append(m)
    add(ci, True)
    for base in ancestors(ci.name):
        if base in TARGETS or base in EXCLUDED_CLASSES:
            continue  # target bases are C# base classes; excluded have none
        if base in RECORDS:
            add(RECORDS[base], False)
    return order

def nearest_target_base(ci):
    for b in ci.bases:
        if b in TARGETS and b not in EXCLUDED_CLASSES:
            return b
        if b in RECORDS and b not in TARGETS:
            # walk through non-target bases (e.g. HwShaderGenerator)
            sub = nearest_target_base(RECORDS[b])
            if sub:
                return sub
    return None

# Methods whose extractor record does not match the real signature:
# emitStructuredResourceBindings is declared with 4 params on the
# (non-target) base HwResourceBindingContext and overridden with 5
# params on every derived context; the 4-param form is hidden by the
# overrides and cannot be called through a derived object.
DENYLIST = {
    (cls, "emitStructuredResourceBindings"):
        "base 4-param signature is hidden by the 5-param override"
    for cls in ("GlslResourceBindingContext", "VkResourceBindingContext",
                "MslResourceBindingContext", "WgslResourceBindingContext")
}
DENYLIST[("SlangShaderGenerator", "requiresLighting")] = (
    "redeclared protected in SlangShaderGenerator; the extractor "
    "record carries the base class's public access")


def emit_class(ci):
    name = ci.name
    cpp_parts, cs_parts = [], []
    base = nearest_target_base(ci)
    base_decl = f" : {base}" if base else " : MxHandleObject"
    cs_parts.append(f"/// <summary>Generated wrapper for C++ {name}.</summary>")
    cs_parts.append(f"public partial class {name}{base_decl}")
    cs_parts.append("{")
    cs_parts.append(f"    internal {name}(int handle) : base(handle) {{ }}")
    idx = 0
    emitted_sigs = set()
    # Constructors -> static New(...)
    if not ci.traits["abstract"]:
        for c in ci.ctors:
            params, _ret, reason = analyze_method(name, c, is_ctor=True)
            if reason:
                note_excluded(name, name + " (ctor)", reason)
                continue
            COVERAGE["ctors_generated"] += 1
            ctor_emitted = False
            for vn in arity_variants(params):
                sig = cs_variant_sig("New", params, vn)
                if sig in emitted_sigs:
                    continue
                emitted_sigs.add(sig)
                ctor_emitted = True
                export = f"mxgen_{name}_New_{idx}"
                EXPORTS.append(export)
                use = params[:vn]
                body = []
                body.append(f'extern "C" int {export}(int self, const uint8_t* in, int inLen, uint8_t* out, int outCap) {{')
                body.append("    try {")
                body.append("        MxReader r; r.p = in; r.len = static_cast<size_t>(inLen);")
                args = []
                for i, p in enumerate(use):
                    body.append("        " + cpp_decode(p.info, f"a{i}"))
                    args.append(p.cpp_arg(f"a{i}"))
                kind, mode = storage_of(name)
                if mode == "value":
                    body.append(f"        auto __obj = std::make_shared<mx::{name}>(mx::{name}({', '.join(args)}));")
                else:
                    body.append(f"        auto __obj = std::make_shared<mx::{name}>({', '.join(args)});")
                body.append("        MxWriter w;")
                if mode == "root":
                    body.append(f"        mxEncHandle(w, mxAddHandle<mx::{kind}>(\"{kind}\", std::static_pointer_cast<mx::{kind}>(__obj)));")
                else:
                    body.append(f"        mxEncHandle(w, mxAddHandle<mx::{name}>(\"{kind}\", __obj));")
                body.append("        return mxFinish(w, out, outCap);")
                body.append("    } catch (const std::exception& e) { return mxFail(e.what()); }")
                body.append(f'    catch (...) {{ return mxFail("unknown C++ exception in {name} ctor"); }}')
                body.append("}")
                cpp_parts.append("\n".join(body))
                cs_parts.append(emit_cs_method(name, "New", params,
                                               {"kind": "object", "cs": name, "cls": name},
                                               True, vn, is_ctor=True)
                                .replace(f"mxgen_{name}_New_{vn}", export)
                                .replace(f"public static {name} New(", f"public static {name} New("))
                # fix export name in C#: emit_cs_method used the pattern
                # mxgen_<Cls>_<Name>_<variant>; align by construction:
                idx += 1
            if not ctor_emitted:
                COVERAGE["ctors_generated"] -= 1
                EXCLUDED.append({"class": name, "method": name + " (ctor)",
                                 "reason": "duplicate C# signature (const or arity-variant overload)"})
    # Methods (own only; C# inheritance carries the rest).
    for m in ci.methods:
        if (name, m["name"]) in DENYLIST:
            COVERAGE["methods_total"] += 1
            note_excluded(name, m["name"], DENYLIST[(name, m["name"])])
            continue
        if m["name"].startswith("operator") or not m["name"]:
            COVERAGE["methods_total"] += 1
            COVERAGE["methods_excluded"] += 1
            EXCLUDED.append({"class": name, "method": m["name"],
                             "reason": "operator; not surfaced as a C# method"})
            continue
        COVERAGE["methods_total"] += 1
        params, ret, reason = analyze_method(name, m)
        if reason:
            note_excluded(name, m["name"], reason)
            continue
        COVERAGE["methods_generated"] += 1
        is_static = bool(m.get("isStatic"))
        method_emitted = False
        for vn in arity_variants(params):
            sig = cs_variant_sig(cs_method_name(m["name"]), params, vn)
            if sig in emitted_sigs:
                continue
            emitted_sigs.add(sig)
            method_emitted = True
            export_idx = idx; idx += 1
            cpp = emit_cpp_call(name, m["name"], params, ret, is_static,
                                vn, "__obj->" if not is_static
                                else f"mx::{name}::", export_idx)
            cpp_parts.append(cpp)
            cs = emit_cs_method(name, m["name"], params, ret, is_static,
                                vn)
            # Align the C# export reference with the C++ export name.
            cs = cs.replace(f"mxgen_{name}_{m['name']}_{vn}",
                            f"mxgen_{name}_{m['name']}_{export_idx}")
            cs_parts.append(cs)
        if not method_emitted:
            COVERAGE["methods_generated"] -= 1
            note_excluded(name, m["name"],
                          "duplicate C# signature (const or arity-variant overload)")
    # Flattened methods of non-target intermediate bases.
    for m in collect_class_methods(ci):
        if m in ci.methods:
            continue
        if (name, m["name"]) in DENYLIST:
            COVERAGE["methods_total"] += 1
            note_excluded(name, m["name"] + " (inherited)",
                          DENYLIST[(name, m["name"])])
            continue
        COVERAGE["methods_total"] += 1
        params, ret, reason = analyze_method(name, m)
        if reason:
            note_excluded(name, m["name"] + " (inherited)", reason)
            continue
        COVERAGE["methods_generated"] += 1
        flat_emitted = False
        for vn in arity_variants(params):
            sig = cs_variant_sig(cs_method_name(m["name"]), params, vn)
            if sig in emitted_sigs:
                continue
            emitted_sigs.add(sig)
            flat_emitted = True
            export_idx = idx; idx += 1
            cpp = emit_cpp_call(name, m["name"], params, ret, False,
                                vn, "__obj->", export_idx)
            cpp_parts.append(cpp)
            cs = emit_cs_method(name, m["name"], params, ret, False, vn)
            cs = cs.replace(f"mxgen_{name}_{m['name']}_{vn}",
                            f"mxgen_{name}_{m['name']}_{export_idx}")
            cs_parts.append(cs)
        if not flat_emitted:
            COVERAGE["methods_generated"] -= 1
            note_excluded(name, m["name"] + " (inherited)",
                          "duplicate C# signature (const or arity-variant overload)")
    cs_parts.append("}")
    return cpp_parts, cs_parts

# ------------------------------------------------------------- free functions
FREE_GROUPS = {"MaterialXCore": "MxCore", "MaterialXFormat": "MxFormat",
               "MaterialXGenShader": "MxGenShader",
               "MaterialXGenGlsl": "MxGenGlsl",
               "MaterialXGenOsl": "MxGenOsl", "MaterialXGenMdl": "MxGenMdl",
               "MaterialXGenMsl": "MxGenMsl", "MaterialXGenSlang": "MxGenSlang"}

def scan_free_functions():
    """Namespace-scope MX_*_API function declarations from the headers."""
    funcs = []
    pat = re.compile(
        r"MX_(?:CORE|FORMAT|GENSHADER|GENGLSL|GENOSL|GENMDL|GENMSL|GENSLANG)_API\s+([^;]+?)\s+(\w+)\s*\((.*?)\)\s*;",
        re.S)
    for comp in COMPONENTS:
        for dp, _dn, fs in os.walk(os.path.join(INC, comp)):
            for fn in sorted(fs):
                if not fn.endswith(".h"):
                    continue
                path = os.path.join(dp, fn)
                text = open(path, encoding="utf-8", errors="ignore").read()
                text = re.sub(r"//[^\n]*", "", text)
                text = re.sub(r"/\*.*?\*/", "", text, flags=re.S)
                for m in pat.finditer(text):
                    ret, name, params = m.group(1).strip(), m.group(2), m.group(3)
                    if name.startswith("operator"):
                        continue
                    if any(t in ret for t in (":", "{", "}", "class ", ";", "MX_")) or len(ret) > 60:
                        continue
                    if name in TARGETS:
                        continue
                    plist = []
                    if params.strip() and params.strip() != "void":
                        for p in split_template_args(params):
                            p = p.strip()
                            dm = re.match(r"^(.*?)\s+(\w+)(\s*=\s*.+)?$", p, re.S)
                            if dm:
                                plist.append({
                                    "name": dm.group(2),
                                    "type": {"spelling": dm.group(1).strip()},
                                    "hasDefault": bool(dm.group(3)),
                                })
                            else:
                                plist.append({
                                    "name": "",
                                    "type": {"spelling": p},
                                    "hasDefault": "=" in p,
                                })
                    funcs.append({"group": FREE_GROUPS[comp], "name": name,
                                  "ret": ret, "params": plist,
                                  "file": os.path.relpath(path, INC)})
    return funcs

FREE_DENYLIST = {
    "getTypeString": "template function (Types.h); the typed-Value facade (MxValue) covers typed creation",
}


def emit_free_function(fn):
    group, name = fn["group"], fn["name"]
    if name in FREE_DENYLIST:
        return None, None, FREE_DENYLIST[name]
    params = []
    for i, raw in enumerate(fn["params"]):
        p = Param(raw, i)
        if p.reason:
            return None, None, f"parameter '{p.name}': {p.reason}"
        params.append(p)
    ret_spelling = fn["ret"]
    if base_name(ret_spelling) == "char" and "*" in ret_spelling:
        ret = {"kind": "string", "cs": "string"}
        reason = None
    else:
        ret, reason = classify(ret_spelling, None)
    if ret is None:
        return None, None, f"return: {reason}"
    form = ptr_or_ref(ret_spelling)
    if ret["kind"] == "object" and form in ("ref", "ptr"):
        ret = dict(ret); ret["borrowed"] = True; ret["is_ptr"] = form == "ptr"
    cpp_parts, cs_parts = [], []
    for vn in arity_variants(params):
        export_idx = len(EXPORTS)
        cpp = emit_cpp_call(group, name, params, ret, True, vn, "mx::",
                            export_idx)
        cpp_parts.append(cpp)
        cs = emit_cs_method(group, name, params, ret, True, vn)
        cs = cs.replace(f"mxgen_{group}_{name}_{vn}",
                        f"mxgen_{group}_{name}_{export_idx}")
        cs_parts.append(cs)
    return cpp_parts, cs_parts, None

# ------------------------------------------------------------- main
def main():
    model = load_model()
    names, target_files = load_targets()
    scan_enums(model)
    fill_enum_members()
    build_classes(model, target_files)

    cpp_parts = ["// shim_generated.cpp - GENERATED by gen_mxapi.py. Do not edit.",
                 '#include "mx_common.h"']
    for tname in sorted(TARGETS):
        rel = os.path.relpath(TARGETS[tname].header, INC)
        cpp_parts.append(f'#include <{rel}>')
    cpp_parts.append("")
    cs_parts = ["// Generated.cs - GENERATED by gen_mxapi.py. Do not edit.",
                "// Typed C# wrappers for the MaterialX C++ API (WASM-backed).",
                f"namespace {CS_NAMESPACE};", ""]

    # Enums first (only those used by generated signatures are emitted;
    # we emit all discovered to keep it simple and stable).
    emitted_enums = set()
    for (parent, nm), info in sorted(ENUMS.items()):
        cs_parts.append(f"public enum {info['cs']}")
        cs_parts.append("{")
        for mname, val in info["members"]:
            cs_parts.append(f"    {mname} = {val},")
        cs_parts.append("}")
        cs_parts.append("")
        emitted_enums.add(info["cs"])
    COVERAGE["enums"] = len(emitted_enums)

    for name in names:
        if name in EXCLUDED_CLASSES:
            COVERAGE["classes_excluded"] += 1
            ci = TARGETS.get(name)
            if ci:
                COVERAGE["methods_total"] += len(ci.methods)
                for m in ci.methods:
                    EXCLUDED.append({"class": name, "method": m["name"],
                                     "reason": EXCLUDED_CLASSES[name]})
                    COVERAGE["methods_excluded"] += 1
            else:
                EXCLUDED.append({"class": name, "method": "",
                                 "reason": EXCLUDED_CLASSES[name]})
            continue
        ci = TARGETS.get(name)
        if ci is None:
            COVERAGE["classes_excluded"] += 1
            EXCLUDED.append({"class": name, "method": "",
                             "reason": "class definition not found by the extractor (feature macro off)"})
            continue
        COVERAGE["classes_generated"] += 1
        c, s = emit_class(ci)
        cpp_parts += c
        cs_parts += s
        cs_parts.append("")

    # Free functions grouped into static classes.
    funcs = scan_free_functions()
    groups = defaultdict(list)
    for fn in funcs:
        groups[fn["group"]].append(fn)
    for group in sorted(groups):
        cs_parts.append(f"/// <summary>Generated wrappers for MaterialX {group} free functions.</summary>")
        cs_parts.append(f"public static class {group}")
        cs_parts.append("{")
        for fn in groups[group]:
            COVERAGE["functions_total"] += 1
            c, s, reason = emit_free_function(fn)
            if reason:
                COVERAGE["functions_excluded"] += 1
                EXCLUDED.append({"class": group, "method": fn["name"],
                                 "reason": reason})
                continue
            COVERAGE["functions_generated"] += 1
            cpp_parts += c
            cs_parts += s
        cs_parts.append("}")
        cs_parts.append("")

    with open(os.path.join(GEN_DIR, "shim_generated.cpp"), "w") as f:
        f.write("\n\n".join(cpp_parts) + "\n")
    with open(os.path.join(GEN_DIR, "Generated.cs"), "w") as f:
        f.write("\n".join(cs_parts) + "\n")
    with open(os.path.join(GEN_DIR, "exports.txt"), "w") as f:
        for e in EXPORTS:
            f.write(e + "\n")
    cov = {
        "classes": {
            "targets": len(names),
            "generated": COVERAGE["classes_generated"],
            "excluded": COVERAGE["classes_excluded"],
        },
        "methods": {
            "total": COVERAGE["methods_total"],
            "generated": COVERAGE["methods_generated"],
            "excluded": COVERAGE["methods_excluded"],
        },
        "ctors_generated": COVERAGE["ctors_generated"],
        "free_functions": {
            "total": COVERAGE["functions_total"],
            "generated": COVERAGE["functions_generated"],
            "excluded": COVERAGE["functions_excluded"],
        },
        "enums": COVERAGE["enums"],
        "exports": len(EXPORTS),
        "exclusions": EXCLUDED,
    }
    with open(os.path.join(GEN_DIR, "coverage.json"), "w") as f:
        json.dump(cov, f, indent=2)
    print(f"classes {cov['classes']['generated']}/{cov['classes']['targets']} "
          f"methods {cov['methods']['generated']}/{cov['methods']['total']} "
          f"ctors {cov['ctors_generated']} "
          f"funcs {cov['free_functions']['generated']}/{cov['free_functions']['total']} "
          f"exports {len(EXPORTS)}")

if __name__ == "__main__":
    main()
