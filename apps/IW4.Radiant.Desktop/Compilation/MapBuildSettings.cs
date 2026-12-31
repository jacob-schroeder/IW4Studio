using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using IW4.Formats.Codecs.D3dbsp;
using IW4.Radiant.Desktop.MapSource;

namespace IW4.Radiant.Desktop.Compilation;

internal sealed class MapBuildSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        IncludeFields = true,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public int LightmapPages { get; init; } = D3dbspGfxCodec.NoLightmapIndex;
    public bool PackWorldDraws { get; init; }
    public string[] GroupPaintMaterials { get; init; } = [];
    public bool StitchLightmaps { get; init; }
    public string[] TerrainCrossMaterialStitchMaterials { get; init; } = [];
    public Dictionary<string, float> TerrainPaintLiftByMaterial { get; init; } = [];
    public string[] ShoreSmoothingMaterials { get; init; } = [];
    public string[] ShoreSlopeMaterials { get; init; } = [];
    public Vector3? ShoreMin { get; init; }
    public Vector3? ShoreMax { get; init; }
    public bool KeepTerrainSun { get; init; }
    public string[] DefaultSunTerrainMaterials { get; init; } = [];
    public string[] SunPrimaryMaterials { get; init; } = [];
    public string[] SunPrimaryTopMaterials { get; init; } = [];
    public Dictionary<string, float> SunPrimaryTopHeights { get; init; } = [];

    public string? SharedSeaMaterial { get; init; }
    public float SharedSeaHeight { get; init; }
    public Vector3 SharedSeaProbe { get; init; }
    public float SharedSeaSpacing { get; init; } = 12;
    public float SharedSeaShelfDepth { get; init; } = 6;
    public float SharedSeaTileOrderSpan { get; init; } = 384;
    public string? BasinMaterial { get; init; }
    public float BasinOpacity { get; init; } = 1;
    // Startup scripts and asset roots only affect linking. Exclude them from the BSP cache key.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
    public MapStartupSettings Startup { get; init; } = new();

    internal static MapBuildSettings Read(string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) return new();
        string path = Path.ChangeExtension(sourcePath, ".build.json");
        try
        {
            using FileStream stream = File.OpenRead(path);
            var settings = JsonSerializer.Deserialize<MapBuildSettings>(stream, JsonOptions)
                ?? throw new JsonException("Expected a JSON object.");
            settings.Validate();
            return settings;
        }
        catch (FileNotFoundException) { return new(); }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"Invalid map build settings in '{path}'. {exception.Message}", exception);
        }
    }

    private void Validate()
    {
        if (LightmapPages is < 1 or > D3dbspGfxCodec.NoLightmapIndex)
            throw new JsonException($"lightmapPages must be between 1 and {D3dbspGfxCodec.NoLightmapIndex}.");
        if (!float.IsFinite(SharedSeaHeight) || !BrushGeometry.IsFinite(SharedSeaProbe) ||
            !float.IsFinite(SharedSeaSpacing) || SharedSeaSpacing <= 0 ||
            !float.IsFinite(SharedSeaShelfDepth) || SharedSeaShelfDepth <= 0 ||
            !float.IsFinite(SharedSeaTileOrderSpan) || SharedSeaTileOrderSpan <= 0 ||
            !float.IsFinite(BasinOpacity) || BasinOpacity is < 0 or > 1)
            throw new JsonException("Water settings require finite coordinates, positive dimensions and opacity from 0 to 1.");
        if (ShoreMin.HasValue != ShoreMax.HasValue || ShoreMin is { } min && ShoreMax is { } max &&
            (!BrushGeometry.IsFinite(min) || !BrushGeometry.IsFinite(max) ||
             min.X > max.X || min.Y > max.Y || min.Z >= max.Z))
            throw new JsonException("Supply both shoreMin and shoreMax with ordered, finite coordinates.");
        if (TerrainPaintLiftByMaterial.Values.Any(value => !float.IsFinite(value)) ||
            SunPrimaryTopHeights.Values.Any(value => !float.IsFinite(value)))
            throw new JsonException("Material heights and paint offsets must be finite.");
        if (GroupPaintMaterials.Concat(TerrainCrossMaterialStitchMaterials).Concat(ShoreSmoothingMaterials)
            .Concat(ShoreSlopeMaterials).Concat(DefaultSunTerrainMaterials).Concat(SunPrimaryMaterials)
            .Concat(SunPrimaryTopMaterials).Concat(SunPrimaryTopHeights.Keys).Concat(TerrainPaintLiftByMaterial.Keys)
            .Any(string.IsNullOrWhiteSpace) || SharedSeaMaterial is "" || BasinMaterial is "")
            throw new JsonException("Material names cannot be empty.");
        Startup.Validate();
    }

    // Primary light 1 is the world sun. Other stages retain their authored primary lights.
    internal const byte WorldSunIndex = 1;

    internal byte TerrainSunIndex(MapTerrain terrain, Vector3 normal, byte stageSunIndex) =>
        normal.Z > .25f && DefaultSunTerrainMaterials.Contains(terrain.Material) ? WorldSunIndex : stageSunIndex;

    internal bool KeepSunPrimary(MapRenderSurface surface) =>
        surface.SunPrimaryLightIndex == WorldSunIndex &&
        (KeepTerrainSun && surface.LightmapSize.HasValue || SunPrimaryMaterials.Contains(surface.Material) ||
         surface.Normal.Z > .99f && (SunPrimaryTopMaterials.Contains(surface.Material) ||
             SunPrimaryTopHeights.TryGetValue(surface.Material, out float height) &&
             MathF.Abs(surface.Vertices[0].Z - height) < .01f));

    internal bool IsShoreEdge(Vector3 a, Vector3 b)
    {
        if (ShoreMin is not { } min || ShoreMax is not { } max) return false;
        Vector3 midpoint = (a + b) * .5f;
        return midpoint.X >= min.X && midpoint.X <= max.X && midpoint.Y >= min.Y && midpoint.Y <= max.Y &&
            midpoint.Z >= min.Z && midpoint.Z < max.Z;
    }

    internal bool IsSharedSeaSurface(MapPolygon polygon) =>
        polygon.Face.Material == SharedSeaMaterial && OceanSurfaceGeometry.IsTop(polygon) &&
        polygon.Vertices.All(vertex => vertex.Z == SharedSeaHeight);

    internal bool IsStillWaterBasin(MapPolygon polygon) =>
        polygon.Face.Material == BasinMaterial && OceanSurfaceGeometry.IsTop(polygon) &&
        polygon.Vertices[0].Z > SharedSeaHeight;
}
