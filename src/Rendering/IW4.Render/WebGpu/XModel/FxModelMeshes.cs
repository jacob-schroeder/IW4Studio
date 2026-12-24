using System.Buffers;
using System.Numerics;
using IW4.Game.Assets.TechniqueSet;
using IW4.Render.EditorPreview;
using IW4.Render.Shaders;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.XModel;

// A model visual keeps its original local geometry. Only its placement and
// lighting change between spawns and between frames.
internal sealed unsafe class FxModelMeshes(GpuResources resources, XModelRenderAuthoredPass packet, int[] attributes)
{
    private readonly Dictionary<FxPreviewVertex[], nint> _buffers = [];
    private readonly List<(nint Buffer, uint Count, uint First)> _draws = [];

    internal static bool Supports(XModelRenderAuthoredPass pass) =>
        pass.ShaderExecution.ConstantDestinations.Any(row => row.CodeMatrix?.Semantic is
            CodeMatrixSemantic.World0 or CodeMatrixSemantic.WorldView0 or CodeMatrixSemantic.WorldViewProjection0) &&
        !pass.ShaderExecution.VertexInputs.Any(input =>
            !input.IsDisabledDefaultAttribute && input.Source == MaterialStreamSource.Color);

    internal bool Prepare(List<FxModelInstance> models, Vector4 lighting, Span<Vector4> rows, out string blocker)
    {
        _draws.Clear();
        for (int i = 0; i < models.Count; i++)
        {
            var model = models[i];
            if (!_buffers.TryGetValue(model.Vertices, out nint buffer))
            {
                int length = checked(model.Vertices.Length * attributes.Length);
                Vector4[] packed = ArrayPool<Vector4>.Shared.Rent(length);
                try
                {
                    if (!FxRenderVertexPayload.Project(model.Vertices, packet.ShaderExecution.VertexInputs,
                            attributes, packed.AsSpan(0, length), out blocker)) return false;
                    fixed (Vector4* values = packed)
                        buffer = (nint)resources.Buffer((ulong)length * (uint)sizeof(Vector4), BufferUsage.Vertex, values);
                    _buffers.Add(model.Vertices, buffer);
                }
                finally
                {
                    ArrayPool<Vector4>.Shared.Return(packed);
                }
            }

            if (_draws.Count == 0 || _draws[^1].Buffer != buffer)
                _draws.Add((buffer, (uint)model.Vertices.Length, (uint)i));
            rows[i * 4] = lighting;
            rows[i * 4 + 1] = model.Placement.Row0;
            rows[i * 4 + 2] = model.Placement.Row1;
            rows[i * 4 + 3] = model.Placement.Row2;
        }
        blocker = string.Empty;
        return true;
    }

    internal void Draw(WebGPU api, RenderPassEncoder* pass, Buffer* instances, ulong bytes, uint count)
    {
        api.RenderPassEncoderSetVertexBuffer(pass, 1, instances, 0, bytes);
        for (int i = 0; i < _draws.Count; i++)
        {
            var draw = _draws[i];
            uint end = i + 1 < _draws.Count ? _draws[i + 1].First : count;
            ulong size = (ulong)draw.Count * (uint)attributes.Length * (uint)sizeof(Vector4);
            api.RenderPassEncoderSetVertexBuffer(pass, 0, (Buffer*)draw.Buffer, 0, size);
            api.RenderPassEncoderDraw(pass, draw.Count, end - draw.First, 0, draw.First);
        }
    }
}
