using System.Numerics;
using System.Runtime.InteropServices;

namespace IW4.Radiant.Desktop.Rendering;

[StructLayout(LayoutKind.Sequential)]
internal struct PreviewLight
{
    internal Vector4 PositionRadius;
    internal Vector4 ColorExponent;
    internal Vector4 DirectionOuter;
    internal Vector4 InnerSpotPrimary;
}
