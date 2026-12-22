using System.Buffers.Binary;
using IW4.Game.Assets;
using IW4.Game.Assets.Localize;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.Sound;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Linker.Linking;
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
