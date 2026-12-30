using MtlxWasmSharp;

namespace MtlxWasmSharp.Tests;

/// <summary>Builds the standard_surface graph the API tests exercise.
/// Mirrors the console runner's BuildGraph exactly, including the
/// overwritten inputs (the final values are part of what the tests
/// pin down).</summary>
internal static class GraphSupport
{
    public static Node BuildGraph(Document doc, bool connectImage = true)
    {
        var surface = doc.AddNode("standard_surface", "mat_surface", "surfaceshader")!;
        surface.SetInputValue("base", 1.0f);
        surface.SetInputValue("base_color", new Color3(0.9f, 0.3f, 0.1f));
        surface.SetInputValue("specular_roughness", 0.5f);
        surface.SetInputValue("specular_roughness", 0.35f);
        surface.SetInputValue("base_color", new Color3(0.2f, 0.5f, 0.9f));
        var material = doc.AddNode("surfacematerial", "mat", "material")!;
        var shaderInput = material.AddInput("surfaceshader", "surfaceshader")!;
        shaderInput.SetConnectedNode(surface);
        var image = doc.AddNode("image", "mat_surface_tex", "color3")!;
        var fileInput = image.AddInput("file", "filename")!;
        fileInput.SetValueString("checker.png");
        if (connectImage)
            surface.GetInput("base_color")!.SetConnectedNode(image);
        return material;
    }
}
