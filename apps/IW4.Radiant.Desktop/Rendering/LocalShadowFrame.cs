using System.Numerics;
using System.Runtime.InteropServices;

namespace IW4.Radiant.Desktop.Rendering;

[StructLayout(LayoutKind.Sequential)]
internal struct LocalShadowFrame
{
    internal Matrix4x4 ViewProjection;
    internal Vector4 PositionRadius;
}
