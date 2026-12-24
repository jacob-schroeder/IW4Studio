using System.Numerics;
using System.Runtime.InteropServices;

namespace IW4.Render.WebGpu;

[StructLayout(LayoutKind.Explicit, Size = 32)]
public readonly struct LightingRay(Vector3 origin, Vector3 direction)
{
    [FieldOffset(0)] public readonly Vector3 Origin = origin;
    [FieldOffset(16)] public readonly Vector3 Direction = direction;
}
