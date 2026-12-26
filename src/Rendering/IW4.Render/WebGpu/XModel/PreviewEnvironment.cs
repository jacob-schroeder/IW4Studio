using System.Numerics;
using IW4.Game.Assets.GfxMap;
using IW4.Render.Lighting;
using IW4.Render.Transforms;
using IW4.Render.WebGpu.Graphics;
using IW4.Render.WebGpu.Maps;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.XModel;

// Standalone assets use neutral viewer lighting. A first-person rig can
// supply the same RSX inputs from the map's light grid at the player's eye.
internal sealed unsafe class PreviewEnvironment(GpuResources resources, MapViewModelLighting? map = null)
{
    internal OutdoorLookup? Outdoor { get; init; }
    internal MapViewModelLighting? Map { get; } = map;

    private const int FaceSize = 32;
    private const int MipCount = 6;
    private static readonly Vector3 Softbox = Vector3.Normalize(new Vector3(-0.38f, 0.22f, 0.90f));
    private Texture* _reflection;
    private TextureView* _cube;
    private TextureView* _lighting;
    private Texture* _atlas;
    private readonly byte[] _tile = new byte[ModelLightingAtlasLayout.TileByteCount];
    private Vector3? _lightingPoint;
    private Vector4 _ambient;
    private Sampler* _cubeSampler;
    private Sampler* _lightSampler;
    private bool? _studio;
    private readonly Dictionary<Vector4, nint> _placements = [];

    internal Vector4 Lighting(bool ambient) =>
        ambient
            ? MapRenderStaticModelLightingAtlasBuilder.DecodeLightProbeAmbientRow(GfxColor.FromRgba(128, 128, 128, 0))
            : ModelLightingAtlasLayout.EntryCoordinates(Map?.Grid is null ? ModelLightingAtlasLayout.StaticEntryCapacity : 0);

    internal Buffer* Placement(Vector4 lighting)
    {
        if (_placements.TryGetValue(lighting, out nint existing)) return (Buffer*)existing;
        // Native local XYZ to the host's X, Z, -Y. rsxWorld subtracts the eye.
        Vector4* rows = stackalloc Vector4[] { lighting, Vector4.UnitX, Vector4.UnitZ, -Vector4.UnitY };
        Buffer* buffer = resources.Buffer(4 * (ulong)sizeof(Vector4), BufferUsage.Vertex, rows);
        _placements.Add(lighting, (nint)buffer);
        return buffer;
    }

    internal void PlaceViewModel(GpuDevice gpu, RenderCamera camera, Matrix4x4 localPlacement)
    {
        // TU1.14 0x8C568 samples near the eye, separately from the gun transform.
        if (Map is not null && _lightingPoint != camera.Position)
        {
            Vector3 eye = RenderCoordinateConverter.RenderToGamePosition(camera.Position);
            Map.UpdateProbe(eye, resources);
            if (Map.Grid is { } grid)
            {
                Span<byte> blended = stackalloc byte[GfxLightGridColors.SerializedSize];
                _ambient = MapRenderStaticModelLightingAtlasBuilder.SampleGridTile(grid, eye, 0, blended, _tile, 0);
                if (_atlas != null)
                    resources.Write(_atlas, 0, ModelLightingAtlasLayout.TileWidth, ModelLightingAtlasLayout.TileHeight,
                        ModelLightingAtlasLayout.TileWidth * 4, _tile, depth: ModelLightingAtlasLayout.TileDepth);
            }
            _lightingPoint = camera.Position;
        }

        // Rotate the rig in native forward/left/up space before mapping it to the eye axes.
        // Only the lighting inputs use the world eye, keeping the placement eye-relative.
        var eyeAxes = Matrix4x4.Create(new Vector4(camera.Forward, 0), new Vector4(-camera.Right, 0),
            new Vector4(camera.Up, 0), Vector4.UnitW);
        var placement = Matrix4x4.Transpose(localPlacement * eyeAxes);
        Vector4* rows = stackalloc Vector4[4];
        rows[1] = placement.GetRow(0);
        rows[2] = placement.GetRow(1);
        rows[3] = placement.GetRow(2);
        foreach (var (lighting, buffer) in _placements)
        {
            rows[0] = Map?.Grid is not null && lighting == Lighting(true) ? _ambient : lighting;
            gpu.Api.QueueWriteBuffer(gpu.Queue, (Buffer*)buffer, 0, rows, (nuint)(4 * sizeof(Vector4)));
        }
    }

    internal void BindLighting(Span<BindGroupEntry> entries, uint binding)
    {
        if (_lighting == null)
        {
            // Keep the native atlas scale for authored shader offsets. Only tile zero moves.
            const TextureUsage usage = TextureUsage.TextureBinding | TextureUsage.CopyDst;
            Texture* image;
            if (Map?.Grid is null)
            {
                image = resources.Image(1, 1, TextureFormat.Rgba8Unorm, 1, usage, dimension: TextureDimension.Dimension3D);
                resources.Write(image, 0, 1, 1, 4, [128, 128, 128, 0]);
            }
            else
            {
                _atlas = resources.Image(ModelLightingAtlasLayout.Width, ModelLightingAtlasLayout.Height,
                    TextureFormat.Rgba8Unorm, 1, usage, depth: ModelLightingAtlasLayout.Depth,
                    dimension: TextureDimension.Dimension3D);
                image = _atlas;
            }
            _lighting = resources.View(image, dimension: TextureViewDimension.Dimension3D);
            _lightSampler = resources.LinearSampler();
        }
        GpuTextures.Bind(entries, binding, _lighting, _lightSampler);
    }

    internal void BindReflection(Span<BindGroupEntry> entries, uint binding)
    {
        if (_cube == null)
        {
            _reflection = resources.Image(FaceSize, FaceSize, TextureFormat.Rgba8Unorm, 1,
                TextureUsage.TextureBinding | TextureUsage.CopyDst, MipCount, depth: 6);
            _cube = resources.View(_reflection, MipCount, TextureViewDimension.DimensionCube);
            _cubeSampler = resources.LinearSampler(MipCount - 1);
        }
        GpuTextures.Bind(entries, binding, _cube, _cubeSampler);
    }

    internal void SetStudio(bool enabled)
    {
        if (_reflection == null || _studio == enabled)
            return;
        Span<byte> pixels = stackalloc byte[FaceSize * FaceSize * 4];
        for (int face = 0; face < 6; face++)
        {
            for (int y = 0; y < FaceSize; y++)
            for (int x = 0; x < FaceSize; x++)
            {
                int offset = (y * FaceSize + x) * 4;
                byte value = enabled ? StudioIntensity(face, x, y) : (byte)0;
                pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = value;
                pixels[offset + 3] = 255;
            }
            for (int mip = 0; mip < MipCount; mip++)
            {
                int size = FaceSize >> mip;
                if (mip != 0)
                    Downsample(pixels, size);
                resources.Write(_reflection, mip, size, size, size * 4, pixels[..(size * size * 4)], face);
            }
        }
        _studio = enabled;
    }

    private static void Downsample(Span<byte> pixels, int size)
    {
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int source = (y * 2 * size + x) * 8;
            int next = source + size * 8;
            byte average = (byte)((pixels[source] + pixels[source + 4] + pixels[next] + pixels[next + 4] + 2) / 4);
            pixels.Slice((y * size + x) * 4, 3).Fill(average);
        }
    }

    private static byte StudioIntensity(int face, int x, int y)
    {
        float s = 2f * (x + 0.5f) / FaceSize - 1f;
        float t = 2f * (y + 0.5f) / FaceSize - 1f;
        Vector3 direction = Vector3.Normalize(face switch
        {
            0 => new Vector3(1f, -t, -s),
            1 => new Vector3(-1f, -t, s),
            2 => new Vector3(s, 1f, t),
            3 => new Vector3(s, -1f, -t),
            4 => new Vector3(s, -t, 1f),
            _ => new Vector3(-s, -t, -1f)
        });
        float z = Math.Clamp((direction.Z - 0.1f) / 0.85f, 0f, 1f);
        float overhead = z * z * (3f - 2f * z);
        float horizon = 1f - MathF.Abs(direction.Z);
        float softbox = MathF.Pow(MathF.Max(Vector3.Dot(direction, Softbox), 0f), 18f);
        float intensity = 0.14f + 0.18f * horizon + 0.32f * overhead + 0.28f * softbox + 0.03f * (1f + direction.X);
        return (byte)MathF.Round(Math.Clamp(intensity, 0.10f, 0.95f) * 255f);
    }
}
