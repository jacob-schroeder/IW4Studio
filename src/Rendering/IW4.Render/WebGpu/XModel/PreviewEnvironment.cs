using System.Numerics;
using IW4.Game.Assets.GfxMap;
using IW4.Render.Lighting;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.XModel;

// Standalone assets have no world light grid or reflection probe. Supply the
// viewer's environment through the same RSX inputs as a placed model.
internal sealed unsafe class PreviewEnvironment(GpuResources resources)
{
    internal OutdoorLookup? Outdoor { get; init; }

    private const int FaceSize = 32;
    private const int MipCount = 6;
    private static readonly Vector3 Softbox = Vector3.Normalize(new Vector3(-0.38f, 0.22f, 0.90f));
    private Texture* _reflection;
    private TextureView* _cube;
    private TextureView* _lighting;
    private Sampler* _cubeSampler;
    private Sampler* _lightSampler;
    private bool? _studio;
    private readonly Dictionary<Vector4, nint> _placements = [];

    internal static Vector4 Lighting(bool ambient) =>
        ambient
            ? MapRenderStaticModelLightingAtlasBuilder.DecodeLightProbeAmbientRow(GfxColor.FromRgba(128, 128, 128, 0))
            : ModelLightingAtlasLayout.EntryCoordinates(ModelLightingAtlasLayout.StaticEntryCapacity);

    internal Buffer* Placement(Vector4 lighting)
    {
        if (_placements.TryGetValue(lighting, out nint existing)) return (Buffer*)existing;
        // Native local XYZ to the host's X, Z, -Y. rsxWorld subtracts the eye.
        Vector4* rows = stackalloc Vector4[] { lighting, Vector4.UnitX, Vector4.UnitZ, -Vector4.UnitY };
        Buffer* buffer = resources.Buffer(4 * (ulong)sizeof(Vector4), BufferUsage.Vertex, rows);
        _placements.Add(lighting, (nint)buffer);
        return buffer;
    }

    internal void BindLighting(Span<BindGroupEntry> entries, uint binding)
    {
        if (_lighting == null)
        {
            // A constant volume is equivalent to a uniform neutral 4x4x4 tile.
            var image = resources.Image(1, 1, TextureFormat.Rgba8Unorm, 1,
                TextureUsage.TextureBinding | TextureUsage.CopyDst, dimension: TextureDimension.Dimension3D);
            resources.Write(image, 0, 1, 1, 4, [128, 128, 128, 0]);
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
