// mx_shim.cpp -- hand-written minimal C ABI for the MaterialX WASI spike.
//
// Vertical slice only: create a document (stdlib imported), build a
// standard_surface material graph programmatically, edit inputs, wire
// an image node into base_color, serialize to .mtlx XML, and generate
// an ESSL shader. String results travel through a pending buffer and
// errors through mx_last_error, mirroring the UsdWasmSharp bridge.

#include <MaterialXCore/Document.h>
#include <MaterialXCore/Node.h>
#include <MaterialXFormat/Util.h>
#include <MaterialXFormat/XmlIo.h>
#include <MaterialXGenGlsl/EsslShaderGenerator.h>
#include <MaterialXGenShader/GenContext.h>
#include <MaterialXGenShader/Shader.h>

#include <cstdio>
#include <cstring>
#include <string>
#include <vector>
#include <sys/stat.h>
#include <sys/types.h>

#include "embedded_resources.h"

namespace mx = MaterialX;

// Emscripten runtime hook referenced by the memory-growth path:
// no-op inside the module (the Wasmtime host reads the exported
// memory directly), same as the UsdWasmSharp shim.
extern "C" void emscripten_notify_memory_growth(size_t) {}

namespace {

std::string g_lastError;
std::string g_pending;
mx::DocumentPtr g_libraryDoc;

struct DocEntry
{
    mx::DocumentPtr doc;
    std::string materialName;
    std::string surfaceName;
    std::string imageName;
};
std::vector<DocEntry> g_docs; // handle = index + 1

int fail(const std::string& msg)
{
    g_lastError = msg;
    return -1;
}

DocEntry* entry(int handle)
{
    if (handle < 1 || handle > static_cast<int>(g_docs.size()))
    {
        return nullptr;
    }
    return &g_docs[handle - 1];
}

bool writeResources()
{
    for (int i = 0; i < kMxResourceCount; i++)
    {
        const MxResourceEntry& e = kMxResources[i];
        std::string path = std::string("/") + e.path;
        // Create parent directories component by component.
        size_t pos = 0;
        while ((pos = path.find('/', pos + 1)) != std::string::npos)
        {
            std::string dir = path.substr(0, pos);
            if (!dir.empty())
            {
                mkdir(dir.c_str(), 0777);
            }
        }
        FILE* f = fopen(path.c_str(), "wb");
        if (!f)
        {
            return false;
        }
        fwrite(kMxResourceBlob + e.offset, 1, e.size, f);
        fclose(f);
    }
    return true;
}

} // anonymous namespace

extern "C" {

// Load embedded stdlib/bxdf/... resources into WASMFS and build the
// shared library document that every created document imports.
int mx_init()
{
    try
    {
        if (!writeResources())
        {
            return fail("failed to write embedded resources to WASMFS");
        }
        g_libraryDoc = mx::createDocument();
        mx::loadLibraries({ "libraries" }, mx::FileSearchPath("/"), g_libraryDoc);
        if (!g_libraryDoc->getNodeDef("ND_standard_surface_surfaceshader"))
        {
            return fail("standard_surface nodedef missing after loadLibraries");
        }
        return 0;
    }
    catch (const std::exception& e)
    {
        return fail(e.what());
    }
}

int mx_doc_create()
{
    try
    {
        if (!g_libraryDoc)
        {
            return fail("mx_init has not run");
        }
        DocEntry e;
        e.doc = mx::createDocument();
        e.doc->importLibrary(g_libraryDoc);
        g_docs.push_back(e);
        return static_cast<int>(g_docs.size());
    }
    catch (const std::exception& e)
    {
        return fail(e.what());
    }
}

int mx_doc_destroy(int handle)
{
    DocEntry* e = entry(handle);
    if (!e)
    {
        return fail("bad document handle");
    }
    e->doc = nullptr;
    e->materialName.clear();
    e->surfaceName.clear();
    e->imageName.clear();
    return 0;
}

// Build: <name> (surfacematerial) -> <name>_surface (standard_surface)
// with constant base / base_color / specular_roughness inputs.
int mx_doc_add_surface_material(int handle, const char* name)
{
    try
    {
        DocEntry* e = entry(handle);
        if (!e || !e->doc)
        {
            return fail("bad document handle");
        }
        std::string matName = name ? name : "material";
        auto surface = e->doc->addNode("standard_surface", matName + "_surface", "surfaceshader");
        surface->setInputValue("base", 1.0f);
        surface->setInputValue("base_color", mx::Color3(0.9f, 0.3f, 0.1f));
        surface->setInputValue("specular_roughness", 0.5f);

        auto material = e->doc->addNode("surfacematerial", matName, "material");
        auto shaderInput = material->addInput("surfaceshader", "surfaceshader");
        shaderInput->setConnectedNode(surface);

        e->materialName = matName;
        e->surfaceName = surface->getName();
        return 0;
    }
    catch (const std::exception& e)
    {
        return fail(e.what());
    }
}

int mx_doc_set_float(int handle, const char* nodeName, const char* inputName, float value)
{
    try
    {
        DocEntry* e = entry(handle);
        if (!e || !e->doc)
        {
            return fail("bad document handle");
        }
        auto node = e->doc->getNode(nodeName ? nodeName : "");
        if (!node)
        {
            return fail(std::string("node not found: ") + (nodeName ? nodeName : ""));
        }
        node->setInputValue(inputName ? inputName : "", value);
        return 0;
    }
    catch (const std::exception& e)
    {
        return fail(e.what());
    }
}

int mx_doc_set_color3(int handle, const char* nodeName, const char* inputName,
                      float r, float g, float b)
{
    try
    {
        DocEntry* e = entry(handle);
        if (!e || !e->doc)
        {
            return fail("bad document handle");
        }
        auto node = e->doc->getNode(nodeName ? nodeName : "");
        if (!node)
        {
            return fail(std::string("node not found: ") + (nodeName ? nodeName : ""));
        }
        node->setInputValue(inputName ? inputName : "", mx::Color3(r, g, b));
        return 0;
    }
    catch (const std::exception& e)
    {
        return fail(e.what());
    }
}

// Add an image node and connect its output to the surface's base_color
// (replacing the constant value as the source of that input).
int mx_doc_connect_image(int handle, const char* fileName)
{
    try
    {
        DocEntry* e = entry(handle);
        if (!e || !e->doc)
        {
            return fail("bad document handle");
        }
        auto surface = e->doc->getNode(e->surfaceName);
        if (!surface)
        {
            return fail("surface node missing; call mx_doc_add_surface_material first");
        }
        auto image = e->doc->addNode("image", e->surfaceName + "_tex", "color3");
        image->setInputValue("file", std::string(fileName ? fileName : ""), "filename");
        auto baseColor = surface->getInput("base_color");
        if (!baseColor)
        {
            baseColor = surface->addInput("base_color", "color3");
        }
        baseColor->setConnectedNode(image);
        e->imageName = image->getName();
        return 0;
    }
    catch (const std::exception& e)
    {
        return fail(e.what());
    }
}

int mx_doc_write_xml(int handle)
{
    try
    {
        DocEntry* e = entry(handle);
        if (!e || !e->doc)
        {
            return fail("bad document handle");
        }
        g_pending = mx::writeToXmlString(e->doc);
        return 0;
    }
    catch (const std::exception& e)
    {
        return fail(e.what());
    }
}

int mx_doc_generate_glsl(int handle)
{
    try
    {
        DocEntry* e = entry(handle);
        if (!e || !e->doc)
        {
            return fail("bad document handle");
        }
        auto material = e->doc->getNode(e->materialName);
        if (!material)
        {
            return fail("material node missing; call mx_doc_add_surface_material first");
        }
        mx::GenContext context(mx::EsslShaderGenerator::create());
        context.registerSourceCodeSearchPath(mx::FileSearchPath("/"));
        mx::ShaderPtr shader = context.getShaderGenerator().generate(
            "mx_spike_shader", material, context);
        if (!shader)
        {
            return fail("shader generation returned null");
        }
        g_pending = "// ==== VERTEX STAGE ====\n" +
                    shader->getSourceCode(mx::Stage::VERTEX) +
                    "\n// ==== PIXEL STAGE ====\n" +
                    shader->getSourceCode(mx::Stage::PIXEL);
        return 0;
    }
    catch (const std::exception& e)
    {
        return fail(e.what());
    }
}

int mx_pending_ptr()
{
    return static_cast<int>(reinterpret_cast<uintptr_t>(g_pending.data()));
}

int mx_pending_size()
{
    return static_cast<int>(g_pending.size());
}

void mx_pending_clear()
{
    g_pending.clear();
    g_pending.shrink_to_fit();
}

// Copy the last error string into a host-provided guest buffer.
// Returns the full length of the error string (excluding NUL).
int mx_last_error(int dst, int cap)
{
    int len = static_cast<int>(g_lastError.size());
    if (dst && cap > 0)
    {
        int n = len < cap - 1 ? len : cap - 1;
        std::memcpy(reinterpret_cast<void*>(static_cast<uintptr_t>(dst)),
                    g_lastError.data(), n);
        reinterpret_cast<char*>(static_cast<uintptr_t>(dst))[n] = '\0';
    }
    return len;
}

} // extern "C"
