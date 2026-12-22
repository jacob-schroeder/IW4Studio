using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace IW4.Game.Math;

[StructLayout(LayoutKind.Explicit)]
public record struct Vec2
{
    [JsonIgnore, FieldOffset(0)] public InlineArray2<float> V;
    // Weapon source files serialize a and b. X and Y are aliases over the same floats.
    [FieldOffset(0)] public float a;
    [FieldOffset(4)] public float b;

    [JsonIgnore] public float X { readonly get => V[0]; set => V[0] = value; }
    [JsonIgnore] public float Y { readonly get => V[1]; set => V[1] = value; }

    public Vec2(float x, float y) : this() => (a, b) = (x, y);
    public readonly bool Equals(Vec2 other) => (a, b).Equals((other.a, other.b));
    public readonly override int GetHashCode() => HashCode.Combine(a, b);
}

[StructLayout(LayoutKind.Explicit)]
public record struct Vec3
{
    [JsonIgnore, FieldOffset(0)] public InlineArray3<float> V;

    [field: FieldOffset(0)] public float X { readonly get; set; }
    [field: FieldOffset(4)] public float Y { readonly get; set; }
    [field: FieldOffset(8)] public float Z { readonly get; set; }

    public Vec3(float x, float y, float z) : this() => (X, Y, Z) = (x, y, z);
    public readonly bool Equals(Vec3 other) => (X, Y, Z).Equals((other.X, other.Y, other.Z));
    public readonly override int GetHashCode() => HashCode.Combine(X, Y, Z);
}

[StructLayout(LayoutKind.Explicit)]
public record struct Vec4
{
    // The array, position components and color channels all share the same four floats.
    [JsonIgnore, FieldOffset(0)] public InlineArray4<float> V;

    [field: FieldOffset(0)] public float X { readonly get; set; }
    [field: FieldOffset(4)] public float Y { readonly get; set; }
    [field: FieldOffset(8)] public float Z { readonly get; set; }
    [field: FieldOffset(12)] public float W { readonly get; set; }

    [JsonIgnore] public float R { readonly get => V[0]; set => V[0] = value; }
    [JsonIgnore] public float G { readonly get => V[1]; set => V[1] = value; }
    [JsonIgnore] public float B { readonly get => V[2]; set => V[2] = value; }
    [JsonIgnore] public float A { readonly get => V[3]; set => V[3] = value; }

    public Vec4(float x, float y, float z, float w) : this() => (X, Y, Z, W) = (x, y, z, w);
    public readonly bool Equals(Vec4 other) => (X, Y, Z, W).Equals((other.X, other.Y, other.Z, other.W));
    public readonly override int GetHashCode() => HashCode.Combine(X, Y, Z, W);
}
