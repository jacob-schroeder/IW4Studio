using System.Numerics;
using IW4.Formats.SourceFormat.Material;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.Material;

namespace IW4.Radiant.Desktop.Materials;

internal sealed record MaterialSource(
    string Name,
    string ImagePath,
    bool IsSky,
    MaterialSamplerState SamplerState)
{
    internal string? SourceDirectory { get; init; }
    internal string? Cod4SourcePath { get; init; }
    internal string? IwdPath { get; init; }
    internal (string Root, string Name)? SourceImage { get; init; }
    internal bool HasPreviewImage => SourceImage is not null || IwdPath is not null || File.Exists(ImagePath);
    internal bool PreviewDefinitionAvailable { get; init; } = true;
    internal string TechniqueSet { get; init; } = "";
    internal Vector3 ColorTint { get; init; } = Vector3.One;
    internal MaterialSource? NormalMap { get; init; }
    internal MaterialSource? SpecularMap { get; init; }
    internal MaterialSource? DetailMap { get; init; }
    internal MaterialSource? WaterFallback { get; init; }
    internal Vector2 DetailScale { get; init; } = Vector2.One;
    internal string TechniqueSetBasename => Path.GetFileName(TechniqueSet);
    internal bool UsesVertexColor => TechniqueSetBasename.StartsWith("wc_", StringComparison.Ordinal);
    internal MaterialWater? Water { get; init; }
    internal OceanWaveSettings? Ocean { get; init; }
    internal string OceanFoamImagePath { get; init; } = "";
    internal bool IsWater => Water is not null;
    internal Vector4 WaterColor { get; init; }
    internal Vector4 EnvMapParms { get; init; }
    internal MaterialSurfaceState Surface { get; init; } = MaterialSurfaceState.Opaque;
    internal MaterialGameFlags GameFlags { get; init; }
    internal MaterialSurfaceTypeBits SurfaceTypeBits { get; init; }

    internal CollisionSurfaceFlags GetCollisionSurfaceFlags()
    {
        var flags = (GameFlags & MaterialGameFlags.NoMarks) != 0
            ? CollisionSurfaceFlags.NoMarks
            : CollisionSurfaceFlags.None;
        if (IsWater)
            flags |= CollisionSurfaceFlags.NoDlight | CollisionSurfaceFlags.NoCastShadow;

        uint bits = (uint)SurfaceTypeBits;
        if (bits == 0) return flags;
        int type = BitOperations.TrailingZeroCount(bits) + 1;
        if (!BitOperations.IsPow2(bits) || type >= (int)MaterialSurfaceType.Count)
            throw new NotSupportedException($"Material '{Name}' has no single supported collision surface type.");
        return flags | (CollisionSurfaceFlags)(type << 20);
    }

    // Direct mp_highrise.ff readback: both w/_default_water and
    // wc/armada_water use DETAIL|WATER and the same native surface flags.
    internal int GetCollisionContents() => IsWater ? 0x08000020 : 1;
}
