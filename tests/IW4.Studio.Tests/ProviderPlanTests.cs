using System.Buffers.Binary;
using IW4.Game.Assets;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.Localize;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.Sound;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Linker.Linking;
using IW4.Linker.Packaging;
using IW4.Loaders.Database;
using Xunit;

namespace IW4.Studio.Tests;

public sealed class ProviderPlanTests
{
    [Fact]
    public void Localize_emits_value_before_name()
    {
        var definition = new LocalizeAsset { Name = "plan/localize-name", Value = "plan/localize-value" };
        LinkAssetPool pool = new([new LinkAssetProviderSource(definition)]);
        byte[] bytes = Link(pool, definition).DecodedBytes!.Value.ToArray();

        int valueOffset = bytes.AsSpan().IndexOf("plan/localize-value\0"u8);
        int nameOffset = bytes.AsSpan().IndexOf("plan/localize-name\0"u8);
        Assert.True(valueOffset >= 0, "The Localize value must be emitted.");
        Assert.True(nameOffset > valueOffset, "Localize native traversal visits Value before Name.");
        Assert.Equal("plan/localize-name", Assert.Single(pool.Providers).OriginalSerializedName);
    }

    [Fact]
    public void Comma_localize_requires_null_value_and_keeps_reference_identity()
    {
        var invalid = new LocalizeAsset { Name = ",plan/external-localize", Value = "unexpected" };
        Assert.Throws<InvalidDataException>(() => new LinkAssetPool([new LinkAssetProviderSource(invalid)]));

        var reference = new LocalizeAsset { Name = ",plan/external-localize" };
        LinkAssetPool pool = new([new LinkAssetProviderSource(reference)]);
        LinkAssetProvider provider = Assert.Single(pool.Providers);
        Assert.True(provider.IsReferencePlaceholder);
        Assert.Equal(",plan/external-localize", provider.OriginalSerializedName);
        Assert.Equal("plan/external-localize", provider.Key.NormalizedName);
        byte[] bytes = Link(pool, reference).DecodedBytes!.Value.ToArray();
        Assert.True(bytes.AsSpan().IndexOf(",plan/external-localize\0"u8) >= 0);
    }

    [Fact]
    public void Comma_phys_preset_rejects_nonzero_body()
    {
        var definition = new PhysPresetAsset { Name = ",plan/preset", Mass = 1.0f };
        Assert.Throws<InvalidDataException>(() => new LinkAssetPool([new LinkAssetProviderSource(definition)]));
    }

    [Fact]
    public void Snd_curve_freezes_knot_words_before_source_array_changes()
    {
        var knots = new SndCurveKnot[SndCurve.MaxKnotCount];
        knots[0] = new SndCurveKnot(1.25f, -2.5f);
        var definition = new SndCurve { Filename = "plan/frozen-curve", KnotCount = 1, Knots = knots };
        LinkAssetPool pool = new([new LinkAssetProviderSource(definition)]);
        knots[0] = new SndCurveKnot(9.0f, 10.0f);

        byte[] bytes = Link(pool, definition).DecodedBytes!.Value.ToArray();
        int nameOffset = bytes.AsSpan().IndexOf("plan/frozen-curve\0"u8);
        Assert.True(nameOffset >= SndCurve.SerializedSize);
        var body = bytes.AsSpan(nameOffset - SndCurve.SerializedSize, SndCurve.SerializedSize);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(body[4..]));
        Assert.Equal(1.25f, BinaryPrimitives.ReadSingleBigEndian(body[8..]));
        Assert.Equal(-2.5f, BinaryPrimitives.ReadSingleBigEndian(body[12..]));
        Assert.False(body[16..].ContainsAnyExcept((byte)0));
    }

    [Fact]
    public void Snd_curve_requires_all_fixed_slots_and_zeroed_external_knots()
    {
        var shortCurve = new SndCurve { Filename = "plan/short-curve", KnotCount = 1,
            Knots = [new SndCurveKnot(1, 2)] };
        Assert.Throws<InvalidDataException>(() => new LinkAssetPool([new LinkAssetProviderSource(shortCurve)]));

        var knots = new SndCurveKnot[SndCurve.MaxKnotCount];
        knots[^1] = new SndCurveKnot(0, 1);
        var external = new SndCurve { Filename = ",plan/external-curve", Knots = knots };
        Assert.Throws<InvalidDataException>(() => new LinkAssetPool([new LinkAssetProviderSource(external)]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Material_layer_name_can_reuse_an_earlier_inline_string_but_cannot_point_past_it(bool pastEnd)
    {
        var material = new MaterialAsset
        {
            Info = new MaterialInfo { Name = "plan/material" },
            TechniqueSet = new MaterialTechniqueSetAsset
            {
                Name = "plan/technique",
                TechniqueSlots = Enumerable.Range(0, MaterialAsset.TechniqueSlotCount)
                    .Select(index => new MaterialTechniqueSlot((MaterialTechniqueType)index, default, null)).ToArray()
            },
            StateBitsEntries = Enumerable.Repeat(new MaterialStateBitsEntry(255), MaterialAsset.TechniqueSlotCount).ToArray(),
            LayerCount = 2,
            SubMaterialNames = [new(0, default, "shared_layer"), new(1, default, null)]
        };
        byte[] source = AssetPackageFixture.FastFile([material.TechniqueSet, material], [material]);
        using var initial = new DbLoadSession();
        var zone = initial.DB_LoadXZone(source, source.Length, "layers.ff", XZoneFlags.DB_ZONE_GAME);
        var original = Assert.IsType<MaterialAsset>(Assert.Single(zone.LoadedAssets).Asset);

        // Both pointer cells precede the first string. Make the second cell reference that string.
        var data = zone.DecodedZone.ToArray();
        var text = "shared_layer\0"u8;
        int start = data.AsSpan().IndexOf(text);
        Assert.True(start >= sizeof(int));
        var secondCell = original.SubMaterialNames[1].Pointer.CellAddress!.Value;
        var target = secondCell.Add(sizeof(int) + (pastEnd ? text.Length : 0));
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(start - sizeof(int)), XPointerCodec.Encode(target));
        var package = new FastFilePackager().Package(data, zone.Header);
        Assert.True(package.Succeeded, string.Join(Environment.NewLine, package.Errors));
        byte[] candidate = package.Bytes!.Value.ToArray();

        using var reader = new DbLoadSession();
        LoadedXZone Load() => reader.DB_LoadXZone(candidate, candidate.Length, "layers.ff", XZoneFlags.DB_ZONE_GAME);
        if (pastEnd)
        {
            Assert.Throws<InvalidDataException>(Load);
            Assert.Empty(reader.ActiveZones);
            return;
        }

        var result = Assert.IsType<MaterialAsset>(Assert.Single(Load().LoadedAssets).Asset);
        Assert.Equal(["shared_layer", "shared_layer"], result.SubMaterialNames.Select(entry => entry.Value));
    }

    [Fact]
    public void Visibility_limit_applies_to_leaves_even_when_their_parent_exceeds_it()
    {
        var parent = new GfxAabbTree
        {
            ChildCount = 2, ChildrenOffset = GfxAabbTree.SerializedSize,
            SurfaceCount = GfxAabbTree.MaxIndexCount + 1
        };
        var world = WorldWithTrees(parent,
            new GfxAabbTree { SurfaceCount = GfxAabbTree.MaxIndexCount },
            new GfxAabbTree { StartSurfIndex = GfxAabbTree.MaxIndexCount, SurfaceCount = 1 });

        LinkAssetPool pool = new([new LinkAssetProviderSource(world)]);
        Link(pool, world);
    }

    [Theory]
    [InlineData(0, 0, "index-list limit")]
    [InlineData(1, 0, "child range")]
    [InlineData(1, 1, "child range")]
    [InlineData(2, GfxAabbTree.SerializedSize, "child range")]
    public void Invalid_visibility_rows_cannot_bypass_leaf_capacity(int children, int offset, string reason)
    {
        var tree = new GfxAabbTree
        {
            ChildCount = (ushort)children, ChildrenOffset = offset,
            SurfaceCount = GfxAabbTree.MaxIndexCount + 1
        };
        var world = WorldWithTrees(tree, new GfxAabbTree());
        var error = Assert.Throws<InvalidDataException>(() => new LinkAssetPool([new LinkAssetProviderSource(world)]));
        Assert.Contains(reason, error.Message);
    }

    [Fact]
    public void Visibility_leaf_rejects_too_many_static_model_indices()
    {
        var tree = new GfxAabbTree
        {
            SModelIndexCount = GfxAabbTree.MaxIndexCount + 1,
            SModelIndexes = new ushort[GfxAabbTree.MaxIndexCount + 1]
        };
        var world = WorldWithTrees(tree);
        var error = Assert.Throws<InvalidDataException>(() => new LinkAssetPool([new LinkAssetProviderSource(world)]));
        Assert.Contains("index-list limit", error.Message);
    }

    private static GfxWorldAsset WorldWithTrees(params GfxAabbTree[] trees) => new()
    {
        Name = "maps/visibility.d3dbsp",
        DpvsPlanes = new GfxWorldDpvsPlanes { CellCount = 1 },
        CellTreeCounts = [new GfxCellTreeCount((uint)trees.Length)],
        CellTrees = [new GfxCellTree { AabbTrees = trees }],
        Cells = [new GfxCell { Pad21 = [0, 0, 0] }],
        LightGrid = new GfxLightGrid
        {
            Mins = [0, 0, 0], Maxs = [0, 0, 0],
            RowAxis = GfxLightGridHorizontalAxis.X, ColAxis = GfxLightGridHorizontalAxis.Y,
            RowDataStart = [0]
        }
    };

    private static ZoneLinkResult Link(LinkAssetPool pool, BaseAsset definition)
    {
        string name = definition.SerializedAssetName!;
        XAssetType type = definition.SerializedAssetType;
        LinkAssetProvider provider = Assert.Single(pool.Providers);
        var root = new LinkRoot("provider", type,
            provider.IsReferencePlaceholder ? LinkRootIntent.External : LinkRootIntent.Owned,
            provider.Key, name, opaqueHeader: null);
        ZoneLinkResult result = new ZoneLinker().Link(new ZoneLinkRequest(pool, [root], 1, 1, []));
        Assert.True(result.Succeeded, string.Join(Environment.NewLine, result.Errors));
        Assert.True(result.DecodedBytes.HasValue);
        return result;
    }
}
