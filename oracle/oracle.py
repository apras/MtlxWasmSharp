#!/usr/bin/env python3
"""Oracle: build the exact same graph with the official MaterialX
Python bindings and generate ESSL, for comparison with the WASM spike.

Graph (must match native/mx_shim.cpp + host/Program.cs):
  mat (surfacematerial) -> mat_surface (standard_surface)
    base = 1.0
    base_color = (0.2, 0.5, 0.9)      [set natively to (0.9,0.3,0.1), then overridden]
    specular_roughness = 0.35          [set natively to 0.5, then overridden]
    base_color <- mat_surface_tex (image, file="checker.png")

Usage: oracle.py <materialx-source-tree> <outdir>
"""
import os
import sys

import MaterialX as mx

try:
    from MaterialX import PyMaterialXGenShader as mxGenShader
except ImportError:
    mxGenShader = None
try:
    from MaterialX import PyMaterialXGenGlsl as mxGenGlsl
except ImportError:
    mxGenGlsl = None

def main() -> int:
    src_tree = sys.argv[1]
    outdir = sys.argv[2]
    os.makedirs(outdir, exist_ok=True)

    doc = mx.createDocument()
    mx.loadLibraries(["libraries"], mx.FileSearchPath(src_tree), doc)

    surface = doc.addNode("standard_surface", "mat_surface", "surfaceshader")
    surface.setInputValue("base", 1.0)
    surface.setInputValue("base_color", mx.Color3(0.9, 0.3, 0.1))
    surface.setInputValue("specular_roughness", 0.5)
    # host-side edits, mirrored:
    surface.setInputValue("specular_roughness", 0.35)
    surface.setInputValue("base_color", mx.Color3(0.2, 0.5, 0.9))

    material = doc.addNode("surfacematerial", "mat", "material")
    shader_input = material.addInput("surfaceshader", "surfaceshader")
    shader_input.setConnectedNode(surface)

    image = doc.addNode("image", "mat_surface_tex", "color3")
    image.setInputValue("file", "checker.png", "filename")
    surface.getInput("base_color").setConnectedNode(image)

    xml = mx.writeToXmlString(doc)
    with open(os.path.join(outdir, "oracle_sample.mtlx"), "w") as fh:
        fh.write(xml)
    print("oracle mtlx: %d chars" % len(xml))
    print(xml)

    if mxGenGlsl is None:
        print("ORACLE GEN UNAVAILABLE: MaterialXGenGlsl python module not importable")
        return 2

    gen = mxGenGlsl.EsslShaderGenerator.create()
    context = mxGenShader.GenContext(gen)
    context.registerSourceCodeSearchPath(mx.FileSearchPath(src_tree))
    shader = gen.generate("mx_spike_shader", material, context)
    combined = ("// ==== VERTEX STAGE ====\n" + shader.getSourceCode(mxGenShader.VERTEX_STAGE)
                + "\n// ==== PIXEL STAGE ====\n" + shader.getSourceCode(mxGenShader.PIXEL_STAGE))
    with open(os.path.join(outdir, "oracle_shader.essl"), "w") as fh:
        fh.write(combined)
    print("oracle glsl: %d chars" % len(combined))
    for probe in ("VERTEX STAGE", "PIXEL STAGE", "standard_surface",
                  "specular_roughness", "sampler2D", "checker"):
        print("oracle glsl contains '%s': %s" % (probe, probe in combined))
    return 0

if __name__ == "__main__":
    sys.exit(main())
