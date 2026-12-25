// mx_runtime.cpp - hand-written runtime for the generated MaterialX
// full-API shim: handle table storage, error/pending protocol,
// release, the shared library document, and the typed-Value factory
// (the C++ Value::createValue<T> is a template, so the typed facade
// goes through createValueFromStrings with an exact type string).
#include "mx_common.h"

#include <MaterialXFormat/Util.h>

#include <cstdio>
#include <sys/stat.h>
#include <sys/types.h>

std::string g_mxLastError;
std::unordered_map<int, MxEntry> g_mxTable;
int g_mxNextHandle = 1;
std::vector<uint8_t> g_mxPending;

namespace {
mx::DocumentPtr g_libraryDoc;
}

extern "C" {

// Copy the last error text into buf (capacity cap); returns its length.
int mxgen_last_error(char* buf, int cap)
{
    int n = static_cast<int>(g_mxLastError.size());
    if (buf && cap > 0) {
        int c = n < cap - 1 ? n : cap - 1;
        std::memcpy(buf, g_mxLastError.data(), static_cast<size_t>(c));
        buf[c] = '\0';
    }
    return n;
}

int mxgen_pending_ptr()
{
    return g_mxPending.empty() ? 0
        : static_cast<int>(reinterpret_cast<intptr_t>(g_mxPending.data()));
}

int mxgen_pending_size()
{
    return static_cast<int>(g_mxPending.size());
}

void mxgen_pending_clear()
{
    g_mxPending.clear();
    g_mxPending.shrink_to_fit();
}

// Retrieve a result that did not fit in the host's out buffer.
int mxgen_fetch_pending(uint8_t* buf, int cap)
{
    int n = static_cast<int>(g_mxPending.size());
    if (buf && cap >= n && n > 0) {
        std::memcpy(buf, g_mxPending.data(), static_cast<size_t>(n));
    }
    g_mxPending.clear();
    return n;
}

// Release one handle (unknown handles are a no-op).
void mx_release(int handle)
{
    g_mxTable.erase(handle);
}

int mx_handle_count()
{
    return static_cast<int>(g_mxTable.size());
}

// Load the embedded standard libraries (written to WASMFS by the
// spike shim's mx_init, which the host runs first) into the shared
// library document used by the generated API.
int mx_full_init()
{
    try
    {
        if (g_libraryDoc) return 0;
        g_libraryDoc = mx::createDocument();
        mx::loadLibraries({ "libraries" }, mx::FileSearchPath("/"), g_libraryDoc);
        if (!g_libraryDoc->getNodeDef("ND_standard_surface_surfaceshader"))
        {
            return mxFail("standard_surface nodedef missing after loadLibraries");
        }
        return 0;
    }
    catch (const std::exception& e)
    {
        return mxFail(e.what());
    }
}

// A generated-table handle for the shared library document, for use
// with Document.importLibrary.
int mx_get_library_document()
{
    if (!g_libraryDoc)
    {
        return mxFail("mx_full_init has not run");
    }
    return mxAddHandle<mx::Element>("Element",
        std::static_pointer_cast<mx::Element>(g_libraryDoc));
}

// Write host-provided bytes to a file inside the guest filesystem,
// creating parent directories component by component (the same way
// the spike shim writes the embedded resources). This is the mirror
// channel that lets a host place real files - e.g. a .mtlx and the
// siblings its xi:include elements reference - where guest-side
// readers (readFromXmlFile) can open them, mirroring UsdWasmSharp's
// SyncFile. Guest paths are plain WASMFS paths ("/mtlx/a.mtlx").
// Returns 0 on success, -1 on error (see mxgen_last_error).
int mx_write_file(const char* path, const uint8_t* data, int len)
{
    try
    {
        if (!path || !*path || len < 0 || (len > 0 && !data))
        {
            return mxFail("mx_write_file: bad arguments");
        }
        std::string p(path);
        size_t pos = 0;
        while ((pos = p.find('/', pos + 1)) != std::string::npos)
        {
            std::string dir = p.substr(0, pos);
            if (!dir.empty())
            {
                mkdir(dir.c_str(), 0777);
            }
        }
        FILE* f = fopen(p.c_str(), "wb");
        if (!f)
        {
            return mxFail("mx_write_file: cannot open " + p);
        }
        if (len > 0 &&
            fwrite(data, 1, static_cast<size_t>(len), f) != static_cast<size_t>(len))
        {
            fclose(f);
            return mxFail("mx_write_file: short write to " + p);
        }
        fclose(f);
        return 0;
    }
    catch (const std::exception& e)
    {
        return mxFail(e.what());
    }
}

// Typed-Value factory: Value::createValueFromStrings with an exact
// MaterialX type string ("float", "color3", "matrix44", ...).
// Returns a generated-table handle for the Value, or -1 on error.
int mx_value_create(const char* type, const char* value)
{
    try
    {
        mx::ValuePtr v = mx::Value::createValueFromStrings(
            value ? value : "", type ? type : "");
        if (!v)
        {
            return mxFail(std::string("cannot create Value of type ") +
                          (type ? type : ""));
        }
        return mxAddHandle<mx::Value>("Value", v);
    }
    catch (const std::exception& e)
    {
        return mxFail(e.what());
    }
}

} // extern "C"
