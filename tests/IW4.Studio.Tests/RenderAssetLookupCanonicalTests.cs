using IW4.Game.Assets;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.LightDef;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.RawFile;
using IW4.Game.Zone;
using IW4.Loaders.Database;
using IW4.Render.Assets;
using IW4.Runtime.Assets;
using Xunit;

namespace IW4.Studio.Tests;

public sealed class RenderAssetLookupCanonicalTests
{
    [Fact]
    public void Lookups_require_the_current_revision_and_return_the_active_provider()
    {
        var pool = new XAssetPool();
        var source = new RenderAssetSource(new DbStreamState(), pool,
            new Dictionary<XBlockAddress, GfxImageAsset>(), [], []);
        var lookup = new RenderAssetLookup(source);
        var placeholder = new RawFileAsset { Name = "shared" };
        pool.DB_AddXAsset(XAssetType.RawFile, ",shared", placeholder, default,
            new byte[RawFileAsset.SerializedSize], out _);
        long placeholderRevision = pool.Revision;
        Assert.True(lookup.TryResolveCanonicalRawFile("SHARED", placeholderRevision, out var first));
        Assert.Same(placeholder, first);

        var raw = new RawFileAsset { Name = "shared" };
        var light = new LightDefAsset { Name = "shared" };
        var material = new MaterialAsset();
        pool.DB_AddXAsset(XAssetType.RawFile, "shared", raw, default,
            new byte[RawFileAsset.SerializedSize], out _);
        pool.DB_AddXAsset(XAssetType.LightDef, "shared", light, default,
            new byte[LightDefAsset.SerializedSize], out _);
        pool.DB_AddXAsset(XAssetType.Material, "shared", material, default,
            new byte[MaterialAsset.SerializedSize], out _);
        long currentRevision = pool.Revision;

        Assert.False(lookup.HasCanonicalAssetPoolRevision(placeholderRevision));
        Assert.True(lookup.HasCanonicalAssetPoolRevision(currentRevision));
        Assert.False(lookup.TryResolveCanonicalRawFile("shared", placeholderRevision, out var stale));
        Assert.Null(stale);
        Assert.True(lookup.TryResolveCanonicalRawFile("SHARED", currentRevision, out var activeRaw));
        Assert.Same(raw, activeRaw);
        Assert.True(lookup.TryResolveCanonicalLightDef("shared", currentRevision, out var activeLight));
        Assert.Same(light, activeLight);
        Assert.True(lookup.TryResolveCanonicalMaterial("shared", currentRevision, out var activeMaterial));
        Assert.Same(material, activeMaterial);
        Assert.False(lookup.TryResolveCanonicalLightDef("absent", currentRevision, out var absent));
        Assert.Null(absent);
    }

    [Fact]
    public void Canonical_lookup_rejects_invalid_name_and_revision()
    {
        var pool = new XAssetPool();
        var lookup = new RenderAssetLookup(new RenderAssetSource(new DbStreamState(), pool,
            new Dictionary<XBlockAddress, GfxImageAsset>(), [], []));

        Assert.Throws<ArgumentException>(() => lookup.TryResolveCanonicalRawFile(" ", pool.Revision, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            lookup.TryResolveCanonicalRawFile("shared", -1, out _));
    }
}
