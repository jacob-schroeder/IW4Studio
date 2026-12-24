using System.Numerics;
using System.Runtime.InteropServices;

namespace IW4.Radiant.Desktop.Rendering;

[StructLayout(LayoutKind.Sequential)]
internal struct FrameUniform
{
    internal Matrix4x4 ViewProjection;
    internal Vector4 EyeFogStart;
    internal Vector4 FogColorDensity;
    internal Vector4 FogEnabledMaxSun;
    internal Vector4 SunDirection;
    internal Vector4 SunColor;
    internal Matrix4x4 SunViewProjection;
    internal Vector4 WaterTime;
    internal Vector4 LocalShadowAtlas;
    internal Vector4 CubicClip;
}
