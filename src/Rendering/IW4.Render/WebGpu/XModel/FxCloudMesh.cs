using System.Numerics;
using IW4.Render.EditorPreview;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.XModel;

internal sealed unsafe class FxCloudMesh
{
    private readonly Buffer* _vertices;
    private readonly Buffer* _indices;
    private readonly ulong _vertexBytes;
    private readonly uint _indexCount;

    internal int FrameCount { get; }
    internal int InstanceRows => FrameCount * 4;

    internal FxCloudMesh(GpuResources resources, int frames, bool positionFirst)
    {
        FrameCount = frames;
        bool spark = frames == 3;
        ReadOnlySpan<ushort> triangle = FxCloudGeometry.Indices(spark);
        ReadOnlySpan<Vector2> uvs = FxCloudGeometry.Corners(spark);
        int corners = uvs.Length;
        int count = FxCloudGeometry.ParticleCount;
        var vertices = new Vector4[count * corners * 2];
        var indices = new ushort[count * triangle.Length];
        for (int i = 0; i < count; i++)
        {
            Vector4 position = new(FxCloudGeometry.Centers[i], 1);
            int first = i * corners;
            for (int j = 0; j < corners; j++)
            {
                int start = (first + j) * 2;
                vertices[start + (positionFirst ? 0 : 1)] = position;
                vertices[start + (positionFirst ? 1 : 0)] = new Vector4(uvs[j], 0, 1);
            }
            for (int j = 0; j < triangle.Length; j++)
                indices[i * triangle.Length + j] = checked((ushort)(first + triangle[j]));
        }

        _vertexBytes = (ulong)vertices.Length * (uint)sizeof(Vector4);
        _indexCount = (uint)indices.Length;
        fixed (Vector4* values = vertices)
            _vertices = resources.Buffer(_vertexBytes, BufferUsage.Vertex, values);
        fixed (ushort* values = indices)
            _indices = resources.Buffer(_indexCount * sizeof(ushort), BufferUsage.Index, values);
    }

    internal void Draw(WebGPU api, RenderPassEncoder* pass, Buffer* instances, ulong bytes,
        ReadOnlySpan<int> shapes)
    {
        api.RenderPassEncoderSetVertexBuffer(pass, 0, _vertices, 0, _vertexBytes);
        api.RenderPassEncoderSetVertexBuffer(pass, 1, instances, 0, bytes);
        api.RenderPassEncoderSetIndexBuffer(pass, _indices, IndexFormat.Uint16, 0, _indexCount * sizeof(ushort));
        // 0x398D60 draws a radius-sorted prefix. Keep adjacent instances in
        // submission order when two shapes use the same translucent material.
        for (int start = 0; start < shapes.Length;)
        {
            int end = start + 1;
            while (end < shapes.Length && shapes[end] == shapes[start]) end++;
            api.RenderPassEncoderDrawIndexed(pass, _indexCount >> shapes[start], (uint)(end - start), 0, 0, (uint)start);
            start = end;
        }
    }

    internal static void WriteFrame(Span<Vector4> rows, in FxCloudFrame frame, Vector3 right, Vector3 up)
    {
        rows[0] = new Vector4(frame.Rotation.X, frame.Rotation.Y, frame.Rotation.Z, frame.Rotation.W);
        rows[1] = frame.Placement;
        rows[2] = FxCloudGeometry.ViewAxis(frame, right, up);
        rows[3] = frame.Color;
    }
}
