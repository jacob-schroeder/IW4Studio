using System.Numerics;
using System.Runtime.InteropServices;
using IW4.Game.Assets.TechniqueSet;
using IW4.Render.Transforms;

namespace IW4.Render.WebGpu.Maps;

// lm/lp vertex programs use ATTR0.w for handedness and ATTR10 for tangent.
// Keep only the required lanes of the 16-register RSX slab on the GPU.
internal readonly record struct MapSurfaceBasis(Vector4 Tangent, uint ColorOrTransform1, uint Transform2)
{
    internal static void Pack(ReadOnlySpan<float> inputs, Span<MapSurfaceBasis> destination, bool world, bool modelColor)
    {
        const int stride = (int)MaterialStreamDestination.Count;
        ReadOnlySpan<Vector4> registers = MemoryMarshal.Cast<float, Vector4>(inputs);
        if (registers.Length != destination.Length * stride)
        {
            // Missing RSX inputs must leave the base color unchanged.
            destination.Fill(new MapSurfaceBasis(Vector4.UnitW, modelColor ? uint.MaxValue : 0, 0));
            return;
        }

        // Single-layer models can use the first terrain transform slot for ATTR3.
        int colorOrTransform = (int)(modelColor ? MaterialStreamDestination.Color0 : MaterialStreamDestination.TexCoord5);
        for (int i = 0; i < destination.Length; i++)
        {
            ReadOnlySpan<Vector4> vertex = registers.Slice(i * stride, stride);
            Vector4 tangent = vertex[(int)MaterialStreamDestination.TexCoord2];
            var direction = new Vector3(tangent.X, tangent.Y, tangent.Z);
            if (world)
                direction = RenderCoordinateConverter.GameToRenderPosition(direction);
            destination[i] = new MapSurfaceBasis(
                new Vector4(direction, vertex[(int)MaterialStreamDestination.Position].W),
                PackUnorm(vertex[colorOrTransform]),
                PackUnorm(vertex[(int)MaterialStreamDestination.TexCoord6]));
        }
    }

    private static uint PackUnorm(Vector4 value)
    {
        Vector4 bytes = Vector4.Round(Vector4.Clamp(value, Vector4.Zero, Vector4.One) * 255f);
        return (uint)bytes.X | (uint)bytes.Y << 8 | (uint)bytes.Z << 16 | (uint)bytes.W << 24;
    }
}
