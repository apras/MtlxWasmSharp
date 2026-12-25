// mx_common.h - shared runtime for the generated MaterialX full-API shim.
//
// Protocol (one signature for every generated export), mirroring the
// UsdWasmSharp bridge:
//   int mxgen_<Class>_<Method>_<n>(int selfHandle, const uint8_t* in,
//                                  int inLen, uint8_t* out, int outCap)
//   - in:  sequence of tagged wire values (the in/inout arguments, in
//          order; pure out parameters are not in `in`)
//   - out: tagged wire value for the return value (None for void),
//          followed by tagged values for out/inout parameters in order
//   - returns: bytes needed in out. If > outCap, the result is kept in
//     a pending slot and the host retrieves it via mx_fetch_pending()
//     (the method is NOT re-executed). Negative = error, see
//     mx_last_error.
//   - every generated export wraps its body in try/catch: C++
//     exceptions become error returns, never WASM exceptions across
//     the boundary (the host surfaces them as MxException; a genuine
//     WASM trap surfaces as MxTrapException).
//
// Handle table: monotonic ids, never reused, kind-tagged entries. The
// kind is the *storage class* name: for polymorphic shared_ptr
// hierarchies it is the hierarchy root (e.g. "Element"), so a handle
// created as Document can be retrieved as Element and dynamically cast
// back. Aliasing shared_ptrs keep borrowed pointees (raw-pointer and
// reference returns) alive through their owner entry.
#pragma once
#include <cstdint>
#include <cstring>
#include <map>
#include <memory>
#include <string>
#include <unordered_map>
#include <utility>
#include <vector>

#include <MaterialXCore/Document.h>
#include <MaterialXCore/Element.h>
#include <MaterialXCore/Geom.h>
#include <MaterialXCore/Look.h>
#include <MaterialXCore/Node.h>
#include <MaterialXCore/Property.h>
#include <MaterialXCore/Types.h>
#include <MaterialXCore/Unit.h>
#include <MaterialXCore/Value.h>
#include <MaterialXCore/Variant.h>
#include <MaterialXFormat/Environ.h>
#include <MaterialXFormat/File.h>
#include <MaterialXFormat/Util.h>
#include <MaterialXFormat/XmlIo.h>
#include <MaterialXGenShader/ColorManagementSystem.h>
#include <MaterialXGenShader/DefaultColorManagementSystem.h>
#include <MaterialXGenShader/Factory.h>
#include <MaterialXGenShader/GenContext.h>
#include <MaterialXGenShader/GenOptions.h>
#include <MaterialXGenShader/GenUserData.h>
#include <MaterialXGenShader/Shader.h>
#include <MaterialXGenShader/ShaderGenerator.h>
#include <MaterialXGenShader/ShaderGraph.h>
#include <MaterialXGenShader/ShaderNode.h>
#include <MaterialXGenShader/ShaderStage.h>
#include <MaterialXGenShader/ShaderTranslator.h>
#include <MaterialXGenShader/Syntax.h>
#include <MaterialXGenShader/TypeDesc.h>
#include <MaterialXGenShader/UnitSystem.h>
#include <MaterialXGenShader/Util.h>
#include <MaterialXGenGlsl/EsslShaderGenerator.h>
#include <MaterialXGenGlsl/EsslSyntax.h>
#include <MaterialXGenGlsl/GlslResourceBindingContext.h>
#include <MaterialXGenGlsl/GlslShaderGenerator.h>
#include <MaterialXGenGlsl/GlslSyntax.h>
#include <MaterialXGenGlsl/VkResourceBindingContext.h>
#include <MaterialXGenGlsl/VkShaderGenerator.h>
#include <MaterialXGenGlsl/VkSyntax.h>
#include <MaterialXGenGlsl/WgslResourceBindingContext.h>
#include <MaterialXGenGlsl/WgslShaderGenerator.h>
#include <MaterialXGenGlsl/WgslSyntax.h>
#ifdef MXGEN_HAS_GENOSL
#include <MaterialXGenOsl/OslShaderGenerator.h>
#include <MaterialXGenOsl/OslSyntax.h>
#endif
#ifdef MXGEN_HAS_GENMDL
#include <MaterialXGenMdl/MdlShaderGenerator.h>
#include <MaterialXGenMdl/MdlSyntax.h>
#endif
#ifdef MXGEN_HAS_GENMSL
#include <MaterialXGenMsl/MslShaderGenerator.h>
#include <MaterialXGenMsl/MslSyntax.h>
#endif
#ifdef MXGEN_HAS_GENSLANG
#include <MaterialXGenSlang/SlangShaderGenerator.h>
#include <MaterialXGenSlang/SlangSyntax.h>
#endif

namespace mx = MaterialX;

// ------------------------------------------------------------------ tags
enum MxTag : uint8_t {
    MxNone = 0, MxBool = 1, MxInt32 = 2, MxInt64 = 3, MxUInt32 = 4,
    MxUInt64 = 5, MxFloat = 6, MxDouble = 7, MxString = 8, MxHandle = 9,
    MxFloatArray = 10, MxList = 11, MxMap = 12, MxValue = 13,
};

// ---------------------------------------------------------------- errors
extern std::string g_mxLastError;
inline int mxFail(const std::string& msg) { g_mxLastError = msg; return -1; }

// ------------------------------------------------------------ handle table
struct MxEntry {
    const char* kind;                 // storage class name (literal)
    std::shared_ptr<void> ptr;        // owning or aliasing (borrowed)
};
extern std::unordered_map<int, MxEntry> g_mxTable;
extern int g_mxNextHandle;            // 0 = invalid; ids never reused
extern std::vector<uint8_t> g_mxPending;

template <typename T>
int mxAddHandle(const char* kind, const std::shared_ptr<T>& p)
{
    if (!p) return 0;
    int h = g_mxNextHandle++;
    g_mxTable[h] = MxEntry{kind, std::static_pointer_cast<void>(p)};
    return h;
}

// Borrowed pointer (raw pointer / reference return): keeps `owner`
// alive through the aliasing shared_ptr; never deletes the pointee.
template <typename T>
int mxAddBorrowed(const char* kind, T* p, const std::shared_ptr<void>& owner)
{
    if (!p) return 0;
    int h = g_mxNextHandle++;
    std::shared_ptr<void> alias(owner, static_cast<void*>(p));
    g_mxTable[h] = MxEntry{kind, alias};
    return h;
}

template <typename T>
std::shared_ptr<T> mxGetHandle(int h, const char* kind)
{
    auto it = g_mxTable.find(h);
    if (it == g_mxTable.end()) return nullptr;
    if (std::strcmp(it->second.kind, kind) != 0) return nullptr;
    return std::static_pointer_cast<T>(it->second.ptr);
}

// ------------------------------------------------------------- wire writer
struct MxWriter {
    std::vector<uint8_t> b;
    void u8(uint8_t v) { b.push_back(v); }
    template <typename T> void pod(T v) {
        const uint8_t* p = reinterpret_cast<const uint8_t*>(&v);
        b.insert(b.end(), p, p + sizeof(T));
    }
    void str(const std::string& s) {
        pod<uint32_t>(static_cast<uint32_t>(s.size()));
        b.insert(b.end(), s.begin(), s.end());
    }
};

struct MxReader {
    const uint8_t* p;
    size_t len;
    size_t pos = 0;
    uint8_t u8() {
        if (pos + 1 > len) throw std::runtime_error("wire: truncated");
        return p[pos++];
    }
    template <typename T> T pod() {
        if (pos + sizeof(T) > len) throw std::runtime_error("wire: truncated");
        T v; std::memcpy(&v, p + pos, sizeof(T)); pos += sizeof(T); return v;
    }
    std::string str() {
        uint32_t n = pod<uint32_t>();
        if (pos + n > len) throw std::runtime_error("wire: truncated string");
        std::string s(reinterpret_cast<const char*>(p) + pos, n); pos += n; return s;
    }
    int handle() {
        uint8_t t = u8();
        if (t == MxNone) return 0;
        if (t != MxHandle) throw std::runtime_error("wire: expected handle");
        return pod<int32_t>();
    }
};

// Finish an export: copy result to out, or park it in the pending slot.
inline int mxFinish(MxWriter& w, uint8_t* out, int cap)
{
    int n = static_cast<int>(w.b.size());
    if (n <= cap && out) {
        if (n) std::memcpy(out, w.b.data(), static_cast<size_t>(n));
    } else {
        g_mxPending = std::move(w.b);
    }
    return n;
}

// ------------------------------------------------------- encode (C++ -> wire)
inline void mxEncNone(MxWriter& w) { w.u8(MxNone); }
inline void mxEncBool(MxWriter& w, bool v) { w.u8(MxBool); w.u8(v ? 1 : 0); }
inline void mxEncI32(MxWriter& w, int32_t v) { w.u8(MxInt32); w.pod(v); }
inline void mxEncI64(MxWriter& w, int64_t v) { w.u8(MxInt64); w.pod(v); }
inline void mxEncU32(MxWriter& w, uint32_t v) { w.u8(MxUInt32); w.pod(v); }
inline void mxEncU64(MxWriter& w, uint64_t v) { w.u8(MxUInt64); w.pod(v); }
inline void mxEncF32(MxWriter& w, float v) { w.u8(MxFloat); w.pod(v); }
inline void mxEncF64(MxWriter& w, double v) { w.u8(MxDouble); w.pod(v); }
inline void mxEncStr(MxWriter& w, const std::string& v) { w.u8(MxString); w.str(v); }
inline void mxEncHandle(MxWriter& w, int h) {
    if (h == 0) { w.u8(MxNone); return; }
    w.u8(MxHandle); w.pod<int32_t>(h);
}
template <typename V>
void mxEncFloatArray(MxWriter& w, const V& v, size_t n)
{
    w.u8(MxFloatArray); w.pod<uint32_t>(static_cast<uint32_t>(n));
    for (size_t i = 0; i < n; i++) w.pod<float>(static_cast<float>(v[i]));
}
inline void mxEncValue(MxWriter& w, const mx::ValuePtr& v)
{
    if (!v) { w.u8(MxNone); return; }
    w.u8(MxValue); w.str(v->getTypeString()); w.str(v->getValueString());
}

// ------------------------------------------------------- decode (wire -> C++)
inline bool mxDecBool(MxReader& r) {
    if (r.u8() != MxBool) throw std::runtime_error("wire: expected bool");
    return r.u8() != 0;
}
inline int32_t mxDecI32(MxReader& r) {
    uint8_t t = r.u8();
    if (t == MxInt32) return r.pod<int32_t>();
    if (t == MxInt64) return static_cast<int32_t>(r.pod<int64_t>());
    throw std::runtime_error("wire: expected int32");
}
inline int64_t mxDecI64(MxReader& r) {
    uint8_t t = r.u8();
    if (t == MxInt64) return r.pod<int64_t>();
    if (t == MxInt32) return r.pod<int32_t>();
    throw std::runtime_error("wire: expected int64");
}
inline uint32_t mxDecU32(MxReader& r) {
    uint8_t t = r.u8();
    if (t == MxUInt32) return r.pod<uint32_t>();
    if (t == MxUInt64) return static_cast<uint32_t>(r.pod<uint64_t>());
    if (t == MxInt32) return static_cast<uint32_t>(r.pod<int32_t>());
    throw std::runtime_error("wire: expected uint32");
}
inline uint64_t mxDecU64(MxReader& r) {
    uint8_t t = r.u8();
    if (t == MxUInt64) return r.pod<uint64_t>();
    if (t == MxUInt32) return r.pod<uint32_t>();
    if (t == MxInt64) return static_cast<uint64_t>(r.pod<int64_t>());
    if (t == MxInt32) return static_cast<uint64_t>(r.pod<int32_t>());
    throw std::runtime_error("wire: expected uint64");
}
inline float mxDecF32(MxReader& r) {
    if (r.u8() != MxFloat) throw std::runtime_error("wire: expected float");
    return r.pod<float>();
}
inline double mxDecF64(MxReader& r) {
    uint8_t t = r.u8();
    if (t == MxDouble) return r.pod<double>();
    if (t == MxFloat) return r.pod<float>();
    throw std::runtime_error("wire: expected double");
}
inline std::string mxDecStr(MxReader& r) {
    uint8_t t = r.u8();
    if (t == MxNone) return std::string();
    if (t != MxString) throw std::runtime_error("wire: expected string");
    return r.str();
}
template <typename V>
V mxDecFloatArray(MxReader& r, size_t expect)
{
    if (r.u8() != MxFloatArray) throw std::runtime_error("wire: expected float array");
    uint32_t n = r.pod<uint32_t>();
    if (n != expect) throw std::runtime_error("wire: float array size mismatch");
    std::vector<float> vals(n);
    for (uint32_t i = 0; i < n; i++) vals[i] = r.pod<float>();
    return V(vals.data(), vals.data() + n);
}
inline mx::ValuePtr mxDecValue(MxReader& r)
{
    uint8_t t = r.u8();
    if (t == MxNone) return nullptr;
    if (t == MxHandle) { // a Value handle may travel as a value too
        int h = r.pod<int32_t>();
        return mxGetHandle<mx::Value>(h, "Value");
    }
    if (t != MxValue) throw std::runtime_error("wire: expected value");
    std::string type = r.str();
    std::string value = r.str();
    mx::ValuePtr v = mx::Value::createValueFromStrings(value, type);
    if (!v) throw std::runtime_error("wire: cannot create Value of type " + type);
    return v;
}
