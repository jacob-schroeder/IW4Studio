using IW4.Game.Assets.Material;
using IW4.Game.Pointers;
using IW4.Game.Zone;

namespace IW4.Game.Assets.Font;

public sealed class FontAsset : BaseAsset
{
    public const int SerializedSize = 24;
    public const int GlyphSerializedSize = 24;

    public override XAssetType SerializedAssetType => XAssetType.Font;
    public XString NamePointer { get; init; }
    public string? Name { get; init; }
    public override string? SerializedAssetName => Name;
    public int PixelHeight { get; init; }
    public int GlyphCount { get; init; }
    public XPointer<MaterialAsset> MaterialPointer { get; init; }
    public MaterialAsset? Material { get; init; }
    public XPointer<MaterialAsset> GlowMaterialPointer { get; init; }
    public MaterialAsset? GlowMaterial { get; init; }
    public XPointer<FontGlyph[]> GlyphsPointer { get; init; }
    public IReadOnlyList<FontGlyph> Glyphs { get; init; } = [];

    public FontAsset CopyWithDetachedGlyphs() => new()
    {
        Offset = Offset,
        RuntimeAddress = RuntimeAddress,
        NamePointer = NamePointer,
        Name = Name,
        PixelHeight = PixelHeight,
        GlyphCount = GlyphCount,
        MaterialPointer = MaterialPointer,
        Material = Material,
        GlowMaterialPointer = GlowMaterialPointer,
        GlowMaterial = GlowMaterial,
        GlyphsPointer = GlyphsPointer,
        Glyphs = Glyphs.ToArray()
    };
}
