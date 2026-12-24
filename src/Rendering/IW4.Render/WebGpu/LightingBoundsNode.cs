using System.Numerics;
using System.Runtime.InteropServices;

namespace IW4.Render.WebGpu;

[StructLayout(LayoutKind.Sequential)]
public readonly struct LightingBoundsNode(Vector3 minimum, int escape, Vector3 maximum, int surface)
{
    public readonly Vector3 Minimum = minimum;
    public readonly int Escape = escape;
    public readonly Vector3 Maximum = maximum;
    public readonly int Surface = surface;
}
