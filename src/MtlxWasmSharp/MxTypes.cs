// MxTypes.cs - hand-written value types and the typed-Value facade.
//
// Design (documented in SUMMARY.md): MaterialX's arithmetic value
// types (Vector2/3/4, Color3/4, Matrix33/44) are pure float math with
// no native state, so they map to C# structs whose operations are
// implemented in managed code following the C++ formulas in
// MaterialXCore/Types.h, instead of handle objects crossing the ABI
// per operation. On the wire they travel as float arrays (row-major
// for matrices, matching the C++ operator[] layout).
//
// The typed Value system maps to the generated `Value` handle class;
// MxValue is the typed factory/accessor facade over it (the C++
// factory Value::createValue<T> is a template, so creation goes
// through Value::createValueFromStrings with exact type/value
// strings, and typed reads parse the canonical value string).
using System.Globalization;

namespace MtlxWasmSharp;

internal static class MxNumFormat
{
    public static string Num(float v) => v.ToString("R", CultureInfo.InvariantCulture);
    public static string Join(IEnumerable<float> v) => string.Join(", ", v.Select(Num));
    public static float[] Parse(string s, int n)
    {
        var parts = s.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != n) throw new MxException($"value string '{s}' does not have {n} components");
        return parts.Select(p => float.Parse(p, CultureInfo.InvariantCulture)).ToArray();
    }
}

public struct Vector2 : IEquatable<Vector2>
{
    public float X, Y;
    public Vector2(float x, float y) { X = x; Y = y; }
    public float this[int i] => i switch { 0 => X, 1 => Y, _ => throw new IndexOutOfRangeException() };
    public float[] ToArray() => new[] { X, Y };
    public static Vector2 FromArray(float[] a) => new(a[0], a[1]);
    public float GetMagnitude() => MathF.Sqrt(X * X + Y * Y);
    public Vector2 GetNormalized() { float m = GetMagnitude(); return new Vector2(X / m, Y / m); }
    public float Dot(Vector2 o) => X * o.X + Y * o.Y;
    public float Cross(Vector2 o) => X * o.Y - Y * o.X;
    public static Vector2 operator +(Vector2 a, Vector2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vector2 operator -(Vector2 a, Vector2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vector2 operator *(Vector2 a, float s) => new(a.X * s, a.Y * s);
    public static Vector2 operator /(Vector2 a, float s) => new(a.X / s, a.Y / s);
    public bool Equals(Vector2 o) => X == o.X && Y == o.Y;
    public override bool Equals(object? o) => o is Vector2 v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(X, Y);
    public override string ToString() => MxNumFormat.Join(ToArray());
}

public struct Vector3 : IEquatable<Vector3>
{
    public float X, Y, Z;
    public Vector3(float x, float y, float z) { X = x; Y = y; Z = z; }
    public float this[int i] => i switch { 0 => X, 1 => Y, 2 => Z, _ => throw new IndexOutOfRangeException() };
    public float[] ToArray() => new[] { X, Y, Z };
    public static Vector3 FromArray(float[] a) => new(a[0], a[1], a[2]);
    public float GetMagnitude() => MathF.Sqrt(X * X + Y * Y + Z * Z);
    public Vector3 GetNormalized() { float m = GetMagnitude(); return new Vector3(X / m, Y / m, Z / m); }
    public float Dot(Vector3 o) => X * o.X + Y * o.Y + Z * o.Z;
    public Vector3 Cross(Vector3 o) => new(Y * o.Z - Z * o.Y, Z * o.X - X * o.Z, X * o.Y - Y * o.X);
    public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vector3 operator *(Vector3 a, float s) => new(a.X * s, a.Y * s, a.Z * s);
    public static Vector3 operator /(Vector3 a, float s) => new(a.X / s, a.Y / s, a.Z / s);
    public bool Equals(Vector3 o) => X == o.X && Y == o.Y && Z == o.Z;
    public override bool Equals(object? o) => o is Vector3 v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(X, Y, Z);
    public override string ToString() => MxNumFormat.Join(ToArray());
}

public struct Vector4 : IEquatable<Vector4>
{
    public float X, Y, Z, W;
    public Vector4(float x, float y, float z, float w) { X = x; Y = y; Z = z; W = w; }
    public float this[int i] => i switch { 0 => X, 1 => Y, 2 => Z, 3 => W, _ => throw new IndexOutOfRangeException() };
    public float[] ToArray() => new[] { X, Y, Z, W };
    public static Vector4 FromArray(float[] a) => new(a[0], a[1], a[2], a[3]);
    public float GetMagnitude() => MathF.Sqrt(X * X + Y * Y + Z * Z + W * W);
    public Vector4 GetNormalized() { float m = GetMagnitude(); return new Vector4(X / m, Y / m, Z / m, W / m); }
    public float Dot(Vector4 o) => X * o.X + Y * o.Y + Z * o.Z + W * o.W;
    public static Vector4 operator +(Vector4 a, Vector4 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z, a.W + b.W);
    public static Vector4 operator -(Vector4 a, Vector4 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z, a.W - b.W);
    public static Vector4 operator *(Vector4 a, float s) => new(a.X * s, a.Y * s, a.Z * s, a.W * s);
    public static Vector4 operator /(Vector4 a, float s) => new(a.X / s, a.Y / s, a.Z / s, a.W / s);
    public bool Equals(Vector4 o) => X == o.X && Y == o.Y && Z == o.Z && W == o.W;
    public override bool Equals(object? o) => o is Vector4 v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(X, Y, Z, W);
    public override string ToString() => MxNumFormat.Join(ToArray());
}

public struct Color3 : IEquatable<Color3>
{
    public float R, G, B;
    public Color3(float r, float g, float b) { R = r; G = g; B = b; }
    public float this[int i] => i switch { 0 => R, 1 => G, 2 => B, _ => throw new IndexOutOfRangeException() };
    public float[] ToArray() => new[] { R, G, B };
    public static Color3 FromArray(float[] a) => new(a[0], a[1], a[2]);
    public float GetMagnitude() => MathF.Sqrt(R * R + G * G + B * B);
    public Color3 LinearToSrgb() => new(
        R <= 0.0031308f ? 12.92f * R : 1.055f * MathF.Pow(R, 1f / 2.4f) - 0.055f,
        G <= 0.0031308f ? 12.92f * G : 1.055f * MathF.Pow(G, 1f / 2.4f) - 0.055f,
        B <= 0.0031308f ? 12.92f * B : 1.055f * MathF.Pow(B, 1f / 2.4f) - 0.055f);
    public Color3 SrgbToLinear() => new(
        R <= 0.04045f ? R / 12.92f : MathF.Pow((R + 0.055f) / 1.055f, 2.4f),
        G <= 0.04045f ? G / 12.92f : MathF.Pow((G + 0.055f) / 1.055f, 2.4f),
        B <= 0.04045f ? B / 12.92f : MathF.Pow((B + 0.055f) / 1.055f, 2.4f));
    public static Color3 operator +(Color3 a, Color3 b) => new(a.R + b.R, a.G + b.G, a.B + b.B);
    public static Color3 operator -(Color3 a, Color3 b) => new(a.R - b.R, a.G - b.G, a.B - b.B);
    public static Color3 operator *(Color3 a, float s) => new(a.R * s, a.G * s, a.B * s);
    public static Color3 operator /(Color3 a, float s) => new(a.R / s, a.G / s, a.B / s);
    public bool Equals(Color3 o) => R == o.R && G == o.G && B == o.B;
    public override bool Equals(object? o) => o is Color3 v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(R, G, B);
    public override string ToString() => MxNumFormat.Join(ToArray());
}

public struct Color4 : IEquatable<Color4>
{
    public float R, G, B, A;
    public Color4(float r, float g, float b, float a) { R = r; G = g; B = b; A = a; }
    public float this[int i] => i switch { 0 => R, 1 => G, 2 => B, 3 => A, _ => throw new IndexOutOfRangeException() };
    public float[] ToArray() => new[] { R, G, B, A };
    public static Color4 FromArray(float[] a) => new(a[0], a[1], a[2], a[3]);
    public float GetMagnitude() => MathF.Sqrt(R * R + G * G + B * B + A * A);
    public static Color4 operator +(Color4 a, Color4 b) => new(a.R + b.R, a.G + b.G, a.B + b.B, a.A + b.A);
    public static Color4 operator -(Color4 a, Color4 b) => new(a.R - b.R, a.G - b.G, a.B - b.B, a.A - b.A);
    public static Color4 operator *(Color4 a, float s) => new(a.R * s, a.G * s, a.B * s, a.A * s);
    public static Color4 operator /(Color4 a, float s) => new(a.R / s, a.G / s, a.B / s, a.A / s);
    public bool Equals(Color4 o) => R == o.R && G == o.G && B == o.B && A == o.A;
    public override bool Equals(object? o) => o is Color4 v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(R, G, B, A);
    public override string ToString() => MxNumFormat.Join(ToArray());
}

public struct Matrix33 : IEquatable<Matrix33>
{
    // Row-major: M[row * 3 + col], matching C++ operator[] layout.
    public float M00, M01, M02, M10, M11, M12, M20, M21, M22;
    public Matrix33(float m00, float m01, float m02, float m10, float m11, float m12, float m20, float m21, float m22)
    { M00 = m00; M01 = m01; M02 = m02; M10 = m10; M11 = m11; M12 = m12; M20 = m20; M21 = m21; M22 = m22; }
    public float this[int i] => ToArray()[i];
    public float[] ToArray() => new[] { M00, M01, M02, M10, M11, M12, M20, M21, M22 };
    public static Matrix33 FromArray(float[] a) => new(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8]);
    public static Matrix33 Identity => new(1, 0, 0, 0, 1, 0, 0, 0, 1);
    public Matrix33 GetTranspose() => new(M00, M10, M20, M01, M11, M21, M02, M12, M22);
    public float GetDeterminant() =>
        M00 * (M11 * M22 - M12 * M21) - M01 * (M10 * M22 - M12 * M20) + M02 * (M10 * M21 - M11 * M20);
    public Matrix33 GetAdjugate() => new(
        M11 * M22 - M12 * M21, M02 * M21 - M01 * M22, M01 * M12 - M02 * M11,
        M12 * M20 - M10 * M22, M00 * M22 - M02 * M20, M02 * M10 - M00 * M12,
        M10 * M21 - M11 * M20, M01 * M20 - M00 * M21, M00 * M11 - M01 * M10);
    public Matrix33 GetInverse() { float d = GetDeterminant(); return GetAdjugate() / d; }
    public Vector3 Multiply(Vector3 v) => new(
        M00 * v.X + M01 * v.Y + M02 * v.Z,
        M10 * v.X + M11 * v.Y + M12 * v.Z,
        M20 * v.X + M21 * v.Y + M22 * v.Z);
    public Vector2 TransformPoint(Vector2 v)
    {
        float w = M20 * v.X + M21 * v.Y + M22;
        return new Vector2((M00 * v.X + M01 * v.Y + M02) / w, (M10 * v.X + M11 * v.Y + M12) / w);
    }
    public Vector2 TransformVector(Vector2 v) => new(M00 * v.X + M01 * v.Y, M10 * v.X + M11 * v.Y);
    public Vector3 TransformNormal(Vector3 v) => GetInverse().GetTranspose().Multiply(v).GetNormalized();
    public static Matrix33 CreateTranslation(Vector2 v) => new(1, 0, v.X, 0, 1, v.Y, 0, 0, 1);
    public static Matrix33 CreateScale(Vector2 v) => new(v.X, 0, 0, 0, v.Y, 0, 0, 0, 1);
    public static Matrix33 CreateRotation(float angle)
    {
        float c = MathF.Cos(angle), s = MathF.Sin(angle);
        return new Matrix33(c, -s, 0, s, c, 0, 0, 0, 1);
    }
    public static Matrix33 operator +(Matrix33 a, Matrix33 b) => FromArray(a.ToArray().Zip(b.ToArray(), (x, y) => x + y).ToArray());
    public static Matrix33 operator -(Matrix33 a, Matrix33 b) => FromArray(a.ToArray().Zip(b.ToArray(), (x, y) => x - y).ToArray());
    public static Matrix33 operator *(Matrix33 a, float s) => FromArray(a.ToArray().Select(x => x * s).ToArray());
    public static Matrix33 operator /(Matrix33 a, float s) => FromArray(a.ToArray().Select(x => x / s).ToArray());
    public static Matrix33 operator *(Matrix33 a, Matrix33 b)
    {
        var r = new float[9];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
            {
                float sum = 0;
                for (int k = 0; k < 3; k++) sum += a.ToArray()[i * 3 + k] * b.ToArray()[k * 3 + j];
                r[i * 3 + j] = sum;
            }
        return FromArray(r);
    }
    public bool Equals(Matrix33 o) => ToArray().SequenceEqual(o.ToArray());
    public override bool Equals(object? o) => o is Matrix33 v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(M00, M11, M22, GetDeterminant());
    public override string ToString() => MxNumFormat.Join(ToArray());
}

public struct Matrix44 : IEquatable<Matrix44>
{
    // Row-major: element [row * 4 + col], matching C++ operator[].
    private readonly float[] _m;
    public Matrix44(params float[] m)
    {
        if (m.Length != 16) throw new ArgumentException("Matrix44 needs 16 elements");
        _m = (float[])m.Clone();
    }
    public float this[int i] => _m[i];
    public float[] ToArray() => (float[])_m.Clone();
    public static Matrix44 FromArray(float[] a) => new(a);
    public static Matrix44 Identity => new(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);
    private float E(int r, int c) => _m[r * 4 + c];
    public Matrix44 GetTranspose()
    {
        var r = new float[16];
        for (int i = 0; i < 4; i++) for (int j = 0; j < 4; j++) r[i * 4 + j] = E(j, i);
        return new Matrix44(r);
    }
    private float MinorDet(int skipR, int skipC)
    {
        var v = new List<float>();
        for (int i = 0; i < 4; i++) for (int j = 0; j < 4; j++) if (i != skipR && j != skipC) v.Add(E(i, j));
        return v[0] * (v[4] * v[8] - v[5] * v[7]) - v[1] * (v[3] * v[8] - v[5] * v[6]) + v[2] * (v[3] * v[7] - v[4] * v[6]);
    }
    public float GetDeterminant()
    {
        float d = 0;
        for (int j = 0; j < 4; j++) d += ((j % 2 == 0) ? 1 : -1) * E(0, j) * MinorDet(0, j);
        return d;
    }
    public Matrix44 GetAdjugate()
    {
        var r = new float[16];
        for (int i = 0; i < 4; i++)
            for (int j = 0; j < 4; j++)
                r[j * 4 + i] = (((i + j) % 2 == 0) ? 1 : -1) * MinorDet(i, j);
        return new Matrix44(r);
    }
    public Matrix44 GetInverse() { float d = GetDeterminant(); return GetAdjugate() / d; }
    public Vector4 Multiply(Vector4 v)
    {
        var a = ToArray(); var x = v.ToArray(); var r = new float[4];
        for (int i = 0; i < 4; i++) { float s = 0; for (int k = 0; k < 4; k++) s += a[i * 4 + k] * x[k]; r[i] = s; }
        return Vector4.FromArray(r);
    }
    public Vector3 TransformPoint(Vector3 v)
    {
        var r = Multiply(new Vector4(v.X, v.Y, v.Z, 1f));
        return new Vector3(r.X / r.W, r.Y / r.W, r.Z / r.W);
    }
    public Vector3 TransformVector(Vector3 v)
    {
        var r = Multiply(new Vector4(v.X, v.Y, v.Z, 0f));
        return new Vector3(r.X, r.Y, r.Z);
    }
    public Vector3 TransformNormal(Vector3 v)
    {
        var r = GetInverse().GetTranspose().Multiply(new Vector4(v.X, v.Y, v.Z, 0f));
        return new Vector3(r.X, r.Y, r.Z).GetNormalized();
    }
    public static Matrix44 CreateTranslation(Vector3 v) => new(1, 0, 0, v.X, 0, 1, 0, v.Y, 0, 0, 1, v.Z, 0, 0, 0, 1);
    public static Matrix44 CreateScale(Vector3 v) => new(v.X, 0, 0, 0, 0, v.Y, 0, 0, 0, 0, v.Z, 0, 0, 0, 0, 1);
    public static Matrix44 CreateRotationX(float a)
    { float c = MathF.Cos(a), s = MathF.Sin(a); return new Matrix44(1, 0, 0, 0, 0, c, -s, 0, 0, s, c, 0, 0, 0, 0, 1); }
    public static Matrix44 CreateRotationY(float a)
    { float c = MathF.Cos(a), s = MathF.Sin(a); return new Matrix44(c, 0, s, 0, 0, 1, 0, 0, -s, 0, c, 0, 0, 0, 0, 1); }
    public static Matrix44 CreateRotationZ(float a)
    { float c = MathF.Cos(a), s = MathF.Sin(a); return new Matrix44(c, -s, 0, 0, s, c, 0, 0, 0, 1, 0, 0, 0, 0, 1); }
    public static Matrix44 operator +(Matrix44 a, Matrix44 b) => new(a.ToArray().Zip(b.ToArray(), (x, y) => x + y).ToArray());
    public static Matrix44 operator -(Matrix44 a, Matrix44 b) => new(a.ToArray().Zip(b.ToArray(), (x, y) => x - y).ToArray());
    public static Matrix44 operator *(Matrix44 a, float s) => new(a.ToArray().Select(x => x * s).ToArray());
    public static Matrix44 operator /(Matrix44 a, float s) => new(a.ToArray().Select(x => x / s).ToArray());
    public static Matrix44 operator *(Matrix44 a, Matrix44 b)
    {
        var r = new float[16]; var x = a.ToArray(); var y = b.ToArray();
        for (int i = 0; i < 4; i++)
            for (int j = 0; j < 4; j++)
            { float s = 0; for (int k = 0; k < 4; k++) s += x[i * 4 + k] * y[k * 4 + j]; r[i * 4 + j] = s; }
        return new Matrix44(r);
    }
    public bool Equals(Matrix44 o) => ToArray().SequenceEqual(o.ToArray());
    public override bool Equals(object? o) => o is Matrix44 v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(_m[0], _m[5], _m[10], _m[15]);
    public override string ToString() => MxNumFormat.Join(ToArray());
}

/// <summary>Typed facade over the generated <see cref="Value"/> handle
/// class: creation for every supported MaterialX data type and typed
/// reads. Mirrors Value::createValue&lt;T&gt; / asA&lt;T&gt;.</summary>
public static class MxValue
{
    /// <summary>Create a Value from exact MaterialX type/value
    /// strings (Value::createValueFromStrings).</summary>
    public static Value CreateFromStrings(string type, string valueString)
        => MxRuntime.CreateValue(type, valueString)!;

    public static Value Create(bool v) => MxRuntime.CreateValue("boolean", v ? "true" : "false")!;
    public static Value Create(int v) => MxRuntime.CreateValue("integer", v.ToString(CultureInfo.InvariantCulture))!;
    public static Value Create(float v) => MxRuntime.CreateValue("float", MxNumFormat.Num(v))!;
    public static Value Create(string v) => MxRuntime.CreateValue("string", v)!;
    public static Value Create(Vector2 v) => MxRuntime.CreateValue("vector2", v.ToString())!;
    public static Value Create(Vector3 v) => MxRuntime.CreateValue("vector3", v.ToString())!;
    public static Value Create(Vector4 v) => MxRuntime.CreateValue("vector4", v.ToString())!;
    public static Value Create(Color3 v) => MxRuntime.CreateValue("color3", v.ToString())!;
    public static Value Create(Color4 v) => MxRuntime.CreateValue("color4", v.ToString())!;
    public static Value Create(Matrix33 v) => MxRuntime.CreateValue("matrix33", v.ToString())!;
    public static Value Create(Matrix44 v) => MxRuntime.CreateValue("matrix44", v.ToString())!;
    public static Value CreateFloatArray(float[] v) => MxRuntime.CreateValue("floatarray", MxNumFormat.Join(v))!;
    public static Value CreateIntArray(int[] v) => MxRuntime.CreateValue("integerarray",
        string.Join(", ", v.Select(i => i.ToString(CultureInfo.InvariantCulture))))!;
    public static Value CreateBoolArray(bool[] v) => MxRuntime.CreateValue("booleanarray",
        string.Join(", ", v.Select(b => b ? "true" : "false")))!;
    public static Value CreateStringArray(string[] v) => MxRuntime.CreateValue("stringarray", string.Join(", ", v))!;

    public static string TypeOf(Value v) => v.GetTypeString();
    public static string StringOf(Value v) => v.GetValueString();

    public static bool AsBool(Value v) => v.GetValueString() == "true";
    public static int AsInt(Value v) => int.Parse(v.GetValueString(), CultureInfo.InvariantCulture);
    public static float AsFloat(Value v) => float.Parse(v.GetValueString(), CultureInfo.InvariantCulture);
    public static string AsString(Value v) => v.GetValueString();
    public static Vector2 AsVector2(Value v) => Vector2.FromArray(MxNumFormat.Parse(v.GetValueString(), 2));
    public static Vector3 AsVector3(Value v) => Vector3.FromArray(MxNumFormat.Parse(v.GetValueString(), 3));
    public static Vector4 AsVector4(Value v) => Vector4.FromArray(MxNumFormat.Parse(v.GetValueString(), 4));
    public static Color3 AsColor3(Value v) => Color3.FromArray(MxNumFormat.Parse(v.GetValueString(), 3));
    public static Color4 AsColor4(Value v) => Color4.FromArray(MxNumFormat.Parse(v.GetValueString(), 4));
    public static Matrix33 AsMatrix33(Value v) => Matrix33.FromArray(MxNumFormat.Parse(v.GetValueString(), 9));
    public static Matrix44 AsMatrix44(Value v) => Matrix44.FromArray(MxNumFormat.Parse(v.GetValueString(), 16));
}

/// <summary>Typed value-setting conveniences. The C++
/// ValueElement::setValue&lt;T&gt; and InterfaceElement::setInputValue&lt;T&gt;
/// are templates; their definitions are exactly "set the type string,
/// then the value string", which is what these do through the
/// generated non-template methods.</summary>
public static class MxTyped
{
    private static void SetTyped(ValueElement e, string type, string valueString)
    {
        e.SetType(type);
        e.SetValueString(valueString);
    }

    public static void SetValue(this ValueElement e, bool v) => SetTyped(e, "boolean", v ? "true" : "false");
    public static void SetValue(this ValueElement e, int v) => SetTyped(e, "integer", v.ToString(CultureInfo.InvariantCulture));
    public static void SetValue(this ValueElement e, float v) => SetTyped(e, "float", MxNumFormat.Num(v));
    public static void SetValue(this ValueElement e, string v) => SetTyped(e, "string", v);
    public static void SetValue(this ValueElement e, Vector2 v) => SetTyped(e, "vector2", v.ToString());
    public static void SetValue(this ValueElement e, Vector3 v) => SetTyped(e, "vector3", v.ToString());
    public static void SetValue(this ValueElement e, Vector4 v) => SetTyped(e, "vector4", v.ToString());
    public static void SetValue(this ValueElement e, Color3 v) => SetTyped(e, "color3", v.ToString());
    public static void SetValue(this ValueElement e, Color4 v) => SetTyped(e, "color4", v.ToString());
    public static void SetValue(this ValueElement e, Matrix33 v) => SetTyped(e, "matrix33", v.ToString());
    public static void SetValue(this ValueElement e, Matrix44 v) => SetTyped(e, "matrix44", v.ToString());
    public static void SetValue(this ValueElement e, Value v) => SetTyped(e, v.GetTypeString(), v.GetValueString());

    private static Input SetInputTyped(InterfaceElement e, string name, string type, string valueString)
    {
        // Mirrors InterfaceElement::setInputValue<T>: reuse the
        // existing input when present, otherwise add it with the type.
        var input = e.GetInput(name) ?? e.AddInput(name, type)
            ?? throw new MxException($"addInput failed for '{name}'");
        input.SetValueString(valueString);
        return input;
    }

    public static Input SetInputValue(this InterfaceElement e, string name, bool v) => SetInputTyped(e, name, "boolean", v ? "true" : "false");
    public static Input SetInputValue(this InterfaceElement e, string name, int v) => SetInputTyped(e, name, "integer", v.ToString(CultureInfo.InvariantCulture));
    public static Input SetInputValue(this InterfaceElement e, string name, float v) => SetInputTyped(e, name, "float", MxNumFormat.Num(v));
    public static Input SetInputValue(this InterfaceElement e, string name, string v) => SetInputTyped(e, name, "string", v);
    public static Input SetInputValue(this InterfaceElement e, string name, Vector2 v) => SetInputTyped(e, name, "vector2", v.ToString());
    public static Input SetInputValue(this InterfaceElement e, string name, Vector3 v) => SetInputTyped(e, name, "vector3", v.ToString());
    public static Input SetInputValue(this InterfaceElement e, string name, Vector4 v) => SetInputTyped(e, name, "vector4", v.ToString());
    public static Input SetInputValue(this InterfaceElement e, string name, Color3 v) => SetInputTyped(e, name, "color3", v.ToString());
    public static Input SetInputValue(this InterfaceElement e, string name, Color4 v) => SetInputTyped(e, name, "color4", v.ToString());
    public static Input SetInputValue(this InterfaceElement e, string name, Matrix33 v) => SetInputTyped(e, name, "matrix33", v.ToString());
    public static Input SetInputValue(this InterfaceElement e, string name, Matrix44 v) => SetInputTyped(e, name, "matrix44", v.ToString());
    public static Input SetInputValue(this InterfaceElement e, string name, Value v) => SetInputTyped(e, name, v.GetTypeString(), v.GetValueString());
}

/// <summary>Entry points mirroring the spike's flow.</summary>
public static class Mx
{
    public static void Initialize(string wasmPath) => MxRuntime.Load(wasmPath);

    /// <summary>Initialize with the module found by auto-discovery
    /// (see <see cref="MxRuntime.Load()"/>): the
    /// MTLX_WASM_SHARP_WASM_PATH environment variable, the application
    /// directory, the per-user module directory, or a parent
    /// directory's out-full/ (a repo clone).</summary>
    public static void Initialize() => MxRuntime.Load();
    public static string Version => MxCore.GetVersionString();
    public static Document CreateDocument()
    {
        var doc = MxCore.CreateDocument()
            ?? throw new MxException("createDocument returned null");
        doc.ImportLibrary(MxRuntime.GetLibraryDocument());
        return doc;
    }
}
