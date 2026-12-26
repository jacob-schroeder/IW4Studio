using System.Numerics;
using IW4.Render.EditorPreview;
using IW4.Render.Transforms;
using IW4.Render.WebGpu.Graphics;
using IW4.Render.WebGpu.Maps;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.XModel;

internal sealed unsafe class PreviewSurface : IDisposable
{
    private readonly GpuDevice _gpu;
    private readonly GpuResources _resources;
    private readonly XModelRenderSurface _surface;
    private readonly bool _fx;
    private readonly List<PreviewVertices> _passes = [];
    private readonly Buffer* _indices;
    private readonly uint _indexCount;
    private Buffer* _wireIndices;
    private Buffer* _collisionIndices;
    private Buffer* _wirePositions;
    private Vector3[]? _hostPositions;
    private Vector3[]? _skinnedPositions;
    private Vector3[]? _skinnedNormals;
    private Vector3[]? _skinnedTangents;
    private bool _posed;

    internal PreviewSurface(GpuDevice gpu, GpuResources resources, XModelRenderSurface surface, bool fx,
        IReadOnlySet<int>? hiddenBones)
    {
        _gpu = gpu;
        _resources = resources;
        _surface = surface;
        _fx = fx;
        if (fx || surface.Indices.Count == 0)
            return;
        uint[] indices = surface.Indices.ToArray();
        int count = hiddenBones is { Count: > 0 } && surface.SkinningVertices is { } vertices
            ? KeepVisibleTriangles(indices, vertices, hiddenBones)
            : indices.Length;
        if (count == 0)
        {
            Hidden = true;
            return;
        }
        _indexCount = checked((uint)count);
        fixed (uint* values = indices)
            _indices = resources.Buffer((ulong)_indexCount * sizeof(uint), BufferUsage.Index, values);
    }

    internal bool IsFx => _fx;
    internal bool Hidden { get; }

    private static int KeepVisibleTriangles(Span<uint> indices, IReadOnlyList<XModelRenderSkinningVertex> vertices,
        IReadOnlySet<int> hiddenBones)
    {
        // Match the Radiant preview's hide-tag rule at attachment seams.
        bool HiddenVertex(uint index)
        {
            if (index >= vertices.Count) return false;
            var weights = vertices[(int)index].Influences;
            if (weights.Length == 0) return false;
            var dominant = weights[0];
            foreach (var weight in weights)
                if (weight.Weight > dominant.Weight)
                    dominant = weight;
            return hiddenBones.Contains(dominant.BoneIndex);
        }

        int count = 0;
        for (int start = 0; start < indices.Length; start += 3)
        {
            var triangle = indices.Slice(start, 3);
            if (HiddenVertex(triangle[0]) && HiddenVertex(triangle[1]) && HiddenVertex(triangle[2]))
                continue;
            triangle.CopyTo(indices[count..]);
            count += 3;
        }
        return count;
    }

    internal PreviewVertices AddPass(XModelRenderAuthoredPass packet, MapSurfaceDraw program, Vector4 lighting)
    {
        var vertices = new PreviewVertices(_gpu, _resources, packet, program, _fx, lighting);
        _passes.Add(vertices);
        return vertices;
    }

    internal string? UpdatePose(IReadOnlyList<Matrix4x4>? palette)
    {
        if (_fx || (!_posed && palette is null))
            return null;

        string? failure = palette is null ? null : Skin(palette);
        _posed = failure is null && palette is not null;
        foreach (PreviewVertices pass in _passes)
            pass.UpdatePose(_posed ? _skinnedPositions : null, _skinnedNormals, _skinnedTangents);
        if (_wirePositions != null)
            UploadLinePositions();
        return failure is null ? null : $"Surface {_surface.GeometrySurfaceIndex} ({_surface.MaterialName}) cannot animate. {failure}";
    }

    internal bool UpdateFx(ReadOnlySpan<FxPreviewVertex> vertices, FxDrawBatch batch,
        RenderCamera camera, out string blocker)
    {
        foreach (PreviewVertices pass in _passes)
        {
            if (!pass.PrepareFx(vertices, batch, camera, out blocker))
                return false;
        }
        foreach (PreviewVertices pass in _passes)
            pass.Upload();
        blocker = string.Empty;
        return true;
    }

    internal void DrawLines(RenderPassEncoder* pass, bool collision)
    {
        var triangles = collision ? _surface.CollisionIndices : _surface.Indices;
        if (triangles.Count == 0 || _surface.Positions.Count == 0)
            return;

        // Inspection buffers are optional and shared across material passes.
        ulong bytes = (ulong)_surface.Positions.Count * (uint)sizeof(Vector3);
        if (_wirePositions == null)
        {
            _wirePositions = _resources.Buffer(bytes, BufferUsage.Vertex);
            UploadLinePositions();
        }
        ref Buffer* indices = ref (collision ? ref _collisionIndices : ref _wireIndices);
        if (indices == null)
            indices = UploadEdges(triangles);
        uint count = checked((uint)triangles.Count * 2);
        _gpu.Api.RenderPassEncoderSetVertexBuffer(pass, 0, _wirePositions, 0, bytes);
        _gpu.Api.RenderPassEncoderSetIndexBuffer(pass, indices, IndexFormat.Uint32, 0,
            (ulong)count * sizeof(uint));
        _gpu.Api.RenderPassEncoderDrawIndexed(pass, count, 1, 0, 0, collision ? 1u : 0u);
    }

    private void UploadLinePositions()
    {
        _hostPositions ??= new Vector3[_surface.Positions.Count];
        for (int i = 0; i < _hostPositions.Length; i++)
            _hostPositions[i] = !_posed
                ? _surface.Positions[i]
                : RenderCoordinateConverter.GameToRenderPosition(_skinnedPositions![i]);
        fixed (Vector3* values = _hostPositions)
            _gpu.Api.QueueWriteBuffer(_gpu.Queue, _wirePositions, 0, values,
                (nuint)(_hostPositions.Length * sizeof(Vector3)));
        _gpu.Check();
    }

    internal void Draw(RenderPassEncoder* pass, PreviewVertices vertices, Buffer* placement)
    {
        if (_fx)
        {
            vertices.DrawFx(pass, placement);
            return;
        }
        _gpu.Api.RenderPassEncoderSetVertexBuffer(pass, 0, vertices.Buffer, 0, vertices.BufferBytes);
        _gpu.Api.RenderPassEncoderSetVertexBuffer(pass, 1, placement, 0, 4 * (ulong)sizeof(Vector4));
        _gpu.Api.RenderPassEncoderSetIndexBuffer(pass, _indices, IndexFormat.Uint32, 0,
            (ulong)_indexCount * sizeof(uint));
        _gpu.Api.RenderPassEncoderDrawIndexed(pass, _indexCount, 1, 0, 0, 0);
    }

    private Buffer* UploadEdges(IReadOnlyList<uint> triangles)
    {
        var edges = new uint[checked(triangles.Count * 2)];
        for (int triangle = 0, edge = 0; triangle < triangles.Count; triangle += 3)
        {
            uint a = triangles[triangle];
            uint b = triangles[triangle + 1];
            uint c = triangles[triangle + 2];
            edges[edge++] = a;
            edges[edge++] = b;
            edges[edge++] = b;
            edges[edge++] = c;
            edges[edge++] = c;
            edges[edge++] = a;
        }
        fixed (uint* values = edges)
            return _resources.Buffer((ulong)edges.Length * sizeof(uint), BufferUsage.Index, values);
    }

    private string? Skin(IReadOnlyList<Matrix4x4> palette)
    {
        if (_surface.SkinningVertices is not { } skinning)
            return "Vertex skinning data is missing.";
        if (palette.Count == 0)
            return "The animation has no bone transforms.";
        _skinnedPositions ??= new Vector3[skinning.Count];
        _skinnedNormals ??= new Vector3[skinning.Count];
        _skinnedTangents ??= new Vector3[skinning.Count];
        for (int vertex = 0; vertex < skinning.Count; vertex++)
        {
            XModelRenderSkinningVertex source = skinning[vertex];
            if (source.Influences.Length == 0)
                return $"Vertex {vertex} has no bone influences.";
            Vector3 position = Vector3.Zero;
            Vector3 normal = Vector3.Zero;
            Vector3 tangent = Vector3.Zero;
            foreach (XModelRenderBoneInfluence influence in source.Influences)
            {
                if ((uint)influence.BoneIndex >= (uint)palette.Count)
                    return $"Vertex {vertex} references missing bone {influence.BoneIndex}.";
                if (!float.IsFinite(influence.Weight) || influence.Weight < 0f)
                    return $"Vertex {vertex} has an invalid weight for bone {influence.BoneIndex}.";
                Matrix4x4 transform = palette[influence.BoneIndex];
                position += Vector3.Transform(source.BindPosition, transform) * influence.Weight;
                normal += Vector3.TransformNormal(source.BindNormal, transform) * influence.Weight;
                tangent += Vector3.TransformNormal(source.BindTangent, transform) * influence.Weight;
            }
            if (!Finite(position) || !Normalize(normal, out normal) ||
                !Normalize(tangent, out tangent))
                return $"Vertex {vertex} has an invalid position, normal or tangent after skinning.";
            _skinnedPositions[vertex] = position;
            _skinnedNormals[vertex] = normal;
            _skinnedTangents[vertex] = tangent;
        }
        return null;
    }

    private static bool Normalize(Vector3 value, out Vector3 normalized)
    {
        normalized = default;
        float lengthSquared = value.LengthSquared();
        if (!float.IsFinite(lengthSquared) || lengthSquared <= float.Epsilon)
            return false;
        normalized = value / MathF.Sqrt(lengthSquared);
        return Finite(normalized);
    }

    private static bool Finite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    public void Dispose()
    {
        foreach (PreviewVertices pass in _passes)
            pass.Dispose();
        _passes.Clear();
    }
}
