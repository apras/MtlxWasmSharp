#!/usr/bin/env python3
"""Full-API oracle: build the spike graph with the official Python
wheel (the reference / 正解) and emit, into <outdir>:
  oracle_sample.mtlx   - the graph WITHOUT library import (pure
                         authored content, for exact XML comparison)
  shader_<backend>.txt - generated shader source per backend
  values.txt           - "type<TAB>valueString" canonical pairs
  version.txt          - MaterialX version string
Usage: oracle_full.py <materialx-source-tree> <outdir>
"""
import os
import sys

import MaterialX as mx
from MaterialX import PyMaterialXGenShader as mxGenShader

BACKENDS = [
    ("essl", "MaterialX.PyMaterialXGenGlsl", "EsslShaderGenerator"),
    ("glsl", "MaterialX.PyMaterialXGenGlsl", "GlslShaderGenerator"),
    ("vk", "MaterialX.PyMaterialXGenGlsl", "VkShaderGenerator"),
    ("wgsl", "MaterialX.PyMaterialXGenGlsl", "WgslShaderGenerator"),
    ("osl", "MaterialX.PyMaterialXGenOsl", "OslShaderGenerator"),
    ("mdl", "MaterialX.PyMaterialXGenMdl", "MdlShaderGenerator"),
    ("msl", "MaterialX.PyMaterialXGenMsl", "MslShaderGenerator"),
    ("slang", "MaterialX.PyMaterialXGenSlang", "SlangShaderGenerator"),
]


def build_graph(doc):
    surface = doc.addNode("standard_surface", "mat_surface", "surfaceshader")
    surface.setInputValue("base", 1.0)
    surface.setInputValue("base_color", mx.Color3(0.9, 0.3, 0.1))
    surface.setInputValue("specular_roughness", 0.5)
    surface.setInputValue("specular_roughness", 0.35)
    surface.setInputValue("base_color", mx.Color3(0.2, 0.5, 0.9))
    material = doc.addNode("surfacematerial", "mat", "material")
    shader_input = material.addInput("surfaceshader", "surfaceshader")
    shader_input.setConnectedNode(surface)
    image = doc.addNode("image", "mat_surface_tex", "color3")
    image.setInputValue("file", "checker.png", "filename")
    surface.getInput("base_color").setConnectedNode(image)
    return material


def main() -> int:
    src_tree = sys.argv[1]
    outdir = sys.argv[2]
    os.makedirs(outdir, exist_ok=True)

    with open(os.path.join(outdir, "version.txt"), "w") as fh:
        fh.write(mx.getVersionString() + "\n")

    # 1) Pure authored graph -> XML (no library import on either side).
    doc = mx.createDocument()
    build_graph(doc)
    xml = mx.writeToXmlString(doc)
    with open(os.path.join(outdir, "oracle_sample.mtlx"), "w") as fh:
        fh.write(xml)
    print("sample mtlx: %d chars" % len(xml))

    # 2) Canonical value strings via a scratch node.
    probe = doc.addNode("constant", "probe", "float")
    cases = [
        ("boolean", True), ("integer", 42), ("float", 0.35),
        ("string", "hello"), ("color3", mx.Color3(0.2, 0.5, 0.9)),
        ("color4", mx.Color4(0.1, 0.2, 0.3, 0.4)),
        ("vector2", mx.Vector2(1.5, -2.25)),
        ("vector3", mx.Vector3(1, 2, 3)),
        ("vector4", mx.Vector4(1, 2, 3, 4)),
        ("matrix33", mx.Matrix33(1, 0, 0, 0, 1, 0, 0, 0, 1)),
        ("matrix44", mx.Matrix44(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 5, 6, 7, 1)),
        ("floatarray", [1.0, 2.5, 3.25]),
        ("integerarray", [1, -2, 3]),
        ("booleanarray", [True, False]),
        ("stringarray", ["a", "b c"]),
    ]
    lines = []
    for i, (typ, val) in enumerate(cases):
        inp = probe.addInput("v%d" % i, typ)
        inp.setValue(val)
        lines.append("%s\t%s" % (inp.getType(), inp.getValueString()))
    with open(os.path.join(outdir, "values.txt"), "w") as fh:
        fh.write("\n".join(lines) + "\n")
    print("values: %d cases" % len(lines))

    # 3) Shader generation per backend (library imported).
    doc2 = mx.createDocument()
    mx.loadLibraries(["libraries"], mx.FileSearchPath(src_tree), doc2)
    material = build_graph(doc2)
    import importlib
    for name, modname, clsname in BACKENDS:
        path = os.path.join(outdir, "shader_%s.txt" % name)
        try:
            mod = importlib.import_module(modname)
            gen = getattr(mod, clsname).create()
            context = mxGenShader.GenContext(gen)
            context.registerSourceCodeSearchPath(mx.FileSearchPath(src_tree))
            shader = gen.generate("mx_spike_shader", material, context)
            parts = []
            for stage, label in ((mxGenShader.VERTEX_STAGE, "VERTEX"),
                                 (mxGenShader.PIXEL_STAGE, "PIXEL")):
                try:
                    parts.append("// ==== %s STAGE ====\n%s" % (label, shader.getSourceCode(stage)))
                except Exception:
                    pass
            text = "\n".join(parts)
            if not text.strip():
                raise RuntimeError("empty shader")
            with open(path, "w") as fh:
                fh.write(text)
            print("backend %s: %d chars" % (name, len(text)))
        except Exception as e:  # noqa: BLE001
            with open(path, "w") as fh:
                fh.write("UNAVAILABLE: %s\n" % e)
            print("backend %s: UNAVAILABLE (%s)" % (name, e))
    return 0


if __name__ == "__main__":
    sys.exit(main())
