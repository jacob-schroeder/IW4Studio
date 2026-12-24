using System.Numerics;
using System.Runtime.InteropServices;

namespace IW4.Radiant.Desktop.Rendering;

[StructLayout(LayoutKind.Sequential)]
internal struct DrawUniform
{
    internal Matrix4x4 Model;
    internal Vector4 Tint;
    internal Vector4 Flags;
    internal Vector4 Material;
    internal Vector4 Maps;
    internal Vector4 WaterShape;
    internal Vector4 WaterMotion;
    internal Vector4 WaterColor;
    internal Vector4 Environment;
    internal Vector4 Compiled;
    internal Vector4 PrimaryPositionRadius;
    internal Vector4 PrimaryColor;
    internal Vector4 PrimaryDirectionOuter;
    internal Vector4 PrimaryInnerExponent;
    internal Vector4 CompiledSunDirection;
    internal Vector4 CompiledSunColor;
}
