using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using IW4.Game.Assets.TechniqueSet;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.Maps;

internal static unsafe class MapRsxVertices
{
    internal const int InputStride = (int)MaterialStreamDestination.Count * 4;

    internal static bool HasInputs(float[] inputs, float[] vertices) =>
        inputs.Length != 0 &&
        inputs.Length == vertices.Length / MapRenderScene.TexturedVertexFloatCount * InputStride;

    internal static Buffer* Upload(GpuResources uploads, float[] inputs, int[] attributes, out ulong size)
    {
        int count = inputs.Length / InputStride;
        int length = checked(count * attributes.Length);
        size = (ulong)length * (uint)sizeof(Vector4);
        Vector4[] packed = ArrayPool<Vector4>.Shared.Rent(length);
        try
        {
            Pack(inputs, attributes, packed.AsSpan(0, length));
            fixed (Vector4* source = packed)
                return uploads.Buffer(size, BufferUsage.Vertex, source);
        }
        finally
        {
            ArrayPool<Vector4>.Shared.Return(packed);
        }
    }

    internal static void Pack(ReadOnlySpan<float> inputs, ReadOnlySpan<int> attributes,
        Span<Vector4> destination)
    {
        ReadOnlySpan<Vector4> registers = MemoryMarshal.Cast<float, Vector4>(inputs);
        int vertexCount = inputs.Length / InputStride;
        int offset = 0;
        for (int vertex = 0; vertex < vertexCount; vertex++)
        {
            foreach (int register in attributes)
                destination[offset++] = registers[vertex * (InputStride / 4) + register];
        }
    }
}
