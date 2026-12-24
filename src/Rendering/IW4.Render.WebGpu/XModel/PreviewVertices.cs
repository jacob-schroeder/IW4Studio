using System.Numerics;
using System.Runtime.InteropServices;
using IW4.Game.Assets.TechniqueSet;
using IW4.Render.EditorPreview;
using IW4.Render.Transforms;
using IW4.Render.WebGpu.Graphics;
using IW4.Render.WebGpu.Maps;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.XModel;

internal sealed unsafe class PreviewVertices : IDisposable
{
    private readonly GpuDevice _gpu;
    private readonly XModelRenderAuthoredPass _packet;
    private readonly int[] _attributes;
    private readonly GpuResources? _stream;
    private readonly GpuResources _resources;
    private readonly Vector4 _lighting;
    private FxModelMeshes? _models;
    private bool _drawingModels;
    private Vector4[] _packed = [];
    private readonly FxCloudMesh? _cloudMesh;
    private int[] _shapes = [];

    private uint _count;
    internal Buffer* Buffer { get; private set; }
    internal ulong BufferBytes { get; private set; }

    internal PreviewVertices(GpuDevice gpu, GpuResources resources, XModelRenderAuthoredPass packet,
        MapSurfaceDraw program, bool fx, Vector4 lighting)
    {
        _gpu = gpu;
        _packet = packet;
        _resources = resources;
        _lighting = lighting;
        _attributes = program.Inputs is { Length: > 0 } inputs
            ? inputs : throw new InvalidDataException("A preview pass needs RSX vertex inputs.");
        _cloudMesh = program.CloudMesh;
        if (fx)
        {
            _stream = new GpuResources(gpu);
            return;
        }

        _count = (uint)(packet.RsxVertexInputs.Length / MapRsxVertices.InputStride);
        Buffer = MapRsxVertices.Upload(resources, packet.RsxVertexInputs, _attributes, out ulong bytes);
        BufferBytes = bytes;
    }

    internal bool PrepareFx(ReadOnlySpan<FxPreviewVertex> vertices, FxDrawBatch batch,
        RenderCamera camera, out string blocker)
    {
        _drawingModels = batch.Models.Count > 0;
        if (_cloudMesh is not null && batch.Clouds.Count > 0 && vertices.IsEmpty && !_drawingModels)
            return PrepareClouds(_cloudMesh, CollectionsMarshal.AsSpan(batch.Clouds), camera, out blocker);

        if (_cloudMesh is not null || batch.Clouds.Count > 0 || _drawingModels != vertices.IsEmpty)
        {
            blocker = "sampled FX geometry does not match its authored vertex program";
            return false;
        }
        if (_drawingModels)
        {
            _models ??= new FxModelMeshes(_resources, _packet, _attributes);
            return _models.Prepare(batch.Models, _lighting, Reserve(batch.Models.Count, 4), out blocker);
        }
        return FxRenderVertexPayload.Project(vertices, _packet.ShaderExecution.VertexInputs, _attributes,
            Reserve(vertices.Length, _attributes.Length), out blocker);
    }

    private Span<Vector4> Reserve(int count, int stride)
    {
        if (_stream is null)
            throw new InvalidOperationException("Only an FX pass can stream geometry.");
        int length = checked(count * stride);
        if (_packed.Length < length)
        {
            int capacity = Math.Max(length, checked(_packed.Length * 2));
            _packed = new Vector4[capacity];
            _stream.Dispose();
            Buffer = _stream.Buffer((ulong)capacity * (uint)sizeof(Vector4), BufferUsage.Vertex);
        }
        _count = (uint)count;
        BufferBytes = (ulong)length * (uint)sizeof(Vector4);
        return _packed.AsSpan(0, length);
    }

    private bool PrepareClouds(FxCloudMesh mesh, ReadOnlySpan<FxCloudInstance> clouds,
        RenderCamera camera, out string blocker)
    {
        Span<Vector4> packed = Reserve(clouds.Length, mesh.InstanceRows);
        if (_shapes.Length < clouds.Length) _shapes = new int[_packed.Length / mesh.InstanceRows];
        Vector3 right = RenderCoordinateConverter.RenderToGamePosition(camera.Right);
        Vector3 up = RenderCoordinateConverter.RenderToGamePosition(camera.Up);
        for (int i = 0; i < clouds.Length; i++)
        {
            ref readonly var cloud = ref clouds[i];
            if (cloud.Spark != (mesh.FrameCount == 3))
            {
                blocker = "cloud shape does not match the authored spark or particle program";
                return false;
            }
            _shapes[i] = (int)cloud.Shape;
            Span<Vector4> rows = packed.Slice(i * mesh.InstanceRows, mesh.InstanceRows);
            FxCloudMesh.WriteFrame(rows, cloud.Current, right, up);
            if (mesh.FrameCount == 1) continue;
            FxCloudMesh.WriteFrame(rows[4..], cloud.Middle, right, up);
            FxCloudMesh.WriteFrame(rows[8..], cloud.Oldest, right, up);
        }
        blocker = string.Empty;
        return true;
    }

    internal void DrawFx(RenderPassEncoder* pass, Buffer* placement)
    {
        WebGPU api = _gpu.Api;
        if (_drawingModels && _models is not null)
        {
            _models.Draw(api, pass, Buffer, BufferBytes, _count);
            return;
        }
        if (_cloudMesh is not null)
        {
            _cloudMesh.Draw(api, pass, Buffer, BufferBytes, _shapes.AsSpan(0, (int)_count));
            return;
        }
        api.RenderPassEncoderSetVertexBuffer(pass, 0, Buffer, 0, BufferBytes);
        api.RenderPassEncoderSetVertexBuffer(pass, 1, placement, 0, 4 * (ulong)sizeof(Vector4));
        api.RenderPassEncoderDraw(pass, _count, 1, 0, 0);
    }

    internal void UpdatePose(Vector3[]? positions, Vector3[]? normals, Vector3[]? tangents)
    {
        // Keep W (including authored handedness), color, UVs and disabled
        // attributes intact. Only the three skinned XYZ lanes change.
        if (_packed.Length == 0 || positions is null)
        {
            if (_packed.Length == 0)
                _packed = new Vector4[checked((int)_count * _attributes.Length)];
            MapRsxVertices.Pack(_packet.RsxVertexInputs, _attributes, _packed);
        }
        if (positions is not null)
        {
            foreach (var binding in _packet.ShaderExecution.VertexInputs)
            {
                if (binding.IsDisabledDefaultAttribute)
                    continue;
                Vector3[]? values = binding.Source switch
                {
                    MaterialStreamSource.Position => positions,
                    MaterialStreamSource.Normal => normals,
                    MaterialStreamSource.Tangent => tangents,
                    _ => null
                };
                if (values is null)
                    continue;
                int offset = Array.IndexOf(_attributes, (int)binding.Destination);
                if (offset < 0)
                    continue;
                foreach (Vector3 value in values)
                {
                    _packed[offset] = new Vector4(value, _packed[offset].W);
                    offset += _attributes.Length;
                }
            }
        }
        Upload();
    }

    internal void Upload()
    {
        fixed (Vector4* values = _packed)
            _gpu.Api.QueueWriteBuffer(_gpu.Queue, Buffer, 0, values, (nuint)BufferBytes);
        _gpu.Check();
    }

    public void Dispose() => _stream?.Dispose();
}
