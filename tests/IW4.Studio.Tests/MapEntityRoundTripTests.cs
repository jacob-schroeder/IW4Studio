using System.Buffers.Binary;
using IW4.Game.Assets;
using IW4.Game.Assets.MapEnts;
using IW4.Game.Math;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Linker.Packaging;
using IW4.Loaders.Database;
using static IW4.Game.Zone.XZoneFlags;
using Xunit;

namespace IW4.Studio.Tests;

public sealed class MapEntityRoundTripTests
{
    [Fact]
    public void Empty_map_and_addon_round_trip_with_absent_payloads()
    {
        var map = new MapEntsAsset { Name = "maps/empty" };
        var addon = new AddonMapEntsAsset { Name = "maps/empty_addon" };
        using var session = new DbLoadSession();
        var zone = Open(session, [map, addon]);

        var loadedMap = Loaded<MapEntsAsset>(zone, XAssetType.MapEnts);
        Assert.Empty(loadedMap.EntityStringBytes);
        Assert.Null(loadedMap.EntityString);
        Assert.Equal(0, loadedMap.NumEntityChars);
        Assert.Empty(loadedMap.Stages);
        Assert.Equal(0, loadedMap.StageCount);
        Assert.Equal(0, loadedMap.EntityStringPointer.Raw);
        Assert.Equal(0, loadedMap.StagesPointer.Raw);
        AssertEmptyTriggers(loadedMap.Trigger);

        var loadedAddon = Loaded<AddonMapEntsAsset>(zone, XAssetType.AddonMapEnts);
        Assert.Empty(loadedAddon.EntityStringBytes);
        Assert.Null(loadedAddon.EntityString);
        Assert.Equal(0, loadedAddon.NumEntityChars);
        Assert.Equal(0, loadedAddon.EntityStringPointer.Raw);
        AssertEmptyTriggers(loadedAddon.Trigger);
    }

    [Fact]
    public void Map_round_trip_preserves_entity_bytes_trigger_graph_and_stage_order()
    {
        byte[] entityBytes = [0x7b, 0x0a, 0x7d, 0x00];
        var map = new MapEntsAsset
        {
            Name = "maps/staged", EntityStringBytes = entityBytes, EntityString = "{\n}",
            NumEntityChars = entityBytes.Length, Trigger = OneTrigger(), StageCount = 2,
            Stages =
            [
                new Stage { StageName = "first", Origin = new Vec3(1, 2, 3), TriggerIndex = 0,
                    SunPrimaryLightIndex = 7, Pad13 = 0x55 },
                new Stage { StageName = "second", Origin = new Vec3(-4, 5, 6), TriggerIndex = 1,
                    SunPrimaryLightIndex = 8, Pad13 = 0x66 }
            ], Pad29To2B = [0x11, 0x22, 0x33]
        };

        using var session = new DbLoadSession();
        var zone = Open(session, [map]);
        var loaded = Loaded<MapEntsAsset>(zone, XAssetType.MapEnts);
        Assert.Equal(entityBytes, loaded.EntityStringBytes);
        Assert.Equal("{\n}", loaded.EntityString);
        Assert.Equal(entityBytes.Length, loaded.NumEntityChars);
        Assert.NotEqual(0, loaded.EntityStringPointer.Raw);
        Assert.NotEqual(0, loaded.StagesPointer.Raw);
        AssertTrigger(loaded.Trigger);
        Assert.Equal(2, loaded.StageCount);
        Assert.Equal(new[] { "first", "second" }, loaded.Stages.Select(stage => stage.StageName));
        Assert.Equal(new Vec3(1, 2, 3), loaded.Stages[0].Origin);
        Assert.Equal(new Vec3(-4, 5, 6), loaded.Stages[1].Origin);
        Assert.Equal((ushort)1, loaded.Stages[1].TriggerIndex);
        Assert.Equal((byte)8, loaded.Stages[1].SunPrimaryLightIndex);
        Assert.Equal((byte)0x66, loaded.Stages[1].Pad13);
        Assert.Equal(new byte[] { 0x11, 0x22, 0x33 }, loaded.Pad29To2B);
    }

    [Fact]
    public void Addon_round_trip_preserves_entity_bytes_and_trigger_graph()
    {
        byte[] entityBytes = [0x63, 0xe9, 0x00];
        var addon = new AddonMapEntsAsset
        {
            Name = "maps/addon", EntityStringBytes = entityBytes, EntityString = "c\u00e9",
            NumEntityChars = entityBytes.Length, Trigger = OneTrigger()
        };

        using var session = new DbLoadSession();
        var zone = Open(session, [addon]);
        var loaded = Loaded<AddonMapEntsAsset>(zone, XAssetType.AddonMapEnts);
        Assert.Equal(entityBytes, loaded.EntityStringBytes);
        Assert.Equal("c\u00e9", loaded.EntityString);
        Assert.Equal(entityBytes.Length, loaded.NumEntityChars);
        Assert.NotEqual(0, loaded.EntityStringPointer.Raw);
        AssertTrigger(loaded.Trigger);
    }

    [Theory]
    [InlineData("entity-count", "NumEntityChars")]
    [InlineData("model-count", "Trigger counts")]
    [InlineData("model-range", "hull range")]
    [InlineData("hull-range", "slab range")]
    [InlineData("stage-count", "StageCount")]
    [InlineData("padding-size", "Pad29To2B")]
    public void Map_rejects_malformed_semantic_sizes_and_ranges(string defect, string expectedError)
    {
        MapTriggers trigger = defect switch
        {
            "model-count" => new MapTriggers { Count = 2, Models = [new TriggerModel()] },
            "model-range" => new MapTriggers
                { Count = 1, Models = [new TriggerModel { FirstHull = 1, HullCount = 1 }] },
            "hull-range" => new MapTriggers
                { HullCount = 1, Hulls = [new TriggerHull { FirstSlab = 1, SlabCount = 1 }] },
            _ => new MapTriggers()
        };
        var map = new MapEntsAsset
        {
            Name = "maps/invalid", EntityStringBytes = [0x41, 0],
            NumEntityChars = defect == "entity-count" ? 3 : 2,
            Trigger = trigger, StageCount = defect == "stage-count" ? (byte)1 : (byte)0,
            Pad29To2B = defect == "padding-size" ? [0x01, 0x02] : []
        };

        var error = Assert.Throws<InvalidDataException>(() =>
            new LinkAssetPool([new LinkAssetProviderSource(map)]));
        Assert.Contains(expectedError, error.Message);
    }

    [Fact]
    public void Addon_rejects_mismatched_trigger_count_after_valid_entity_bytes()
    {
        var addon = new AddonMapEntsAsset
        {
            Name = "maps/invalid_addon", EntityStringBytes = [0x41, 0], NumEntityChars = 2,
            Trigger = new MapTriggers { SlabCount = 1 }
        };
        var error = Assert.Throws<InvalidDataException>(() =>
            new LinkAssetPool([new LinkAssetProviderSource(addon)]));
        Assert.Contains("Trigger counts", error.Message);
    }

    [Theory]
    [InlineData(4, 0, "entityString")]
    [InlineData(4, 0x40000001, "packed")]
    [InlineData(8, -1, "negative")]
    [InlineData(12, -1, "Int32")]
    [InlineData(36, 0, "stages")]
    public void Invalid_wire_fields_fail_before_publishing_a_zone(int offset, int replacement, string reason)
    {
        var map = new MapEntsAsset
        {
            Name = "maps/corrupt", EntityStringBytes = [0x41, 0], NumEntityChars = 2,
            StageCount = 1, Stages = [new Stage { StageName = "start" }]
        };
        using var source = new DbLoadSession();
        var zone = Open(source, [map]);
        var root = Loaded<MapEntsAsset>(zone, XAssetType.MapEnts);

        // Corrupt a single root field after linking. Repack the zone so frame checksums are still valid.
        var bytes = zone.DecodedZone.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(root.Offset + offset), replacement);
        var package = new FastFilePackager().Package(bytes, zone.Header);
        Assert.True(package.Succeeded, string.Join(Environment.NewLine, package.Errors));
        var file = package.Bytes!.Value.ToArray();

        using var reader = new DbLoadSession();
        var error = Assert.Throws<InvalidDataException>(() =>
            reader.DB_LoadXZone(file, file.Length, "corrupt.ff", DB_ZONE_GAME));
        Assert.Contains(reason, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(reader.ActiveZones);
        Assert.Empty(reader.AssetPool.Slots);
    }

    private static MapTriggers OneTrigger() => new()
    {
        Count = 1, Models = [new TriggerModel { Contents = 0x1234, FirstHull = 0, HullCount = 1 }],
        HullCount = 1, Hulls = [new TriggerHull
        {
            Bounds = new Bounds { MidPoint = new Vec3(2, 3, 4), HalfSize = new Vec3(5, 6, 7) },
            Contents = 0x5678, FirstSlab = 0, SlabCount = 1
        }],
        SlabCount = 1, Slabs = [new TriggerSlab
            { Dir = new Vec3(0, 1, 0), MidPoint = 2.5f, HalfSize = 1.25f }]
    };

    private static void AssertTrigger(MapTriggers trigger)
    {
        Assert.Equal((uint)1, trigger.Count);
        Assert.Equal((uint)1, trigger.HullCount);
        Assert.Equal((uint)1, trigger.SlabCount);
        Assert.NotEqual(0, trigger.ModelsPointer.Raw);
        Assert.NotEqual(0, trigger.HullsPointer.Raw);
        Assert.NotEqual(0, trigger.SlabsPointer.Raw);
        var model = Assert.Single(trigger.Models);
        Assert.Equal(0x1234, model.Contents);
        Assert.Equal((ushort)1, model.HullCount);
        var hull = Assert.Single(trigger.Hulls);
        Assert.Equal(new Vec3(2, 3, 4), hull.Bounds.MidPoint);
        Assert.Equal(new Vec3(5, 6, 7), hull.Bounds.HalfSize);
        Assert.Equal(0x5678, hull.Contents);
        Assert.Equal((ushort)1, hull.SlabCount);
        var slab = Assert.Single(trigger.Slabs);
        Assert.Equal(new Vec3(0, 1, 0), slab.Dir);
        Assert.Equal(2.5f, slab.MidPoint);
        Assert.Equal(1.25f, slab.HalfSize);
    }

    private static void AssertEmptyTriggers(MapTriggers trigger)
    {
        Assert.Equal((uint)0, trigger.Count);
        Assert.Equal((uint)0, trigger.HullCount);
        Assert.Equal((uint)0, trigger.SlabCount);
        Assert.Equal(0, trigger.ModelsPointer.Raw);
        Assert.Equal(0, trigger.HullsPointer.Raw);
        Assert.Equal(0, trigger.SlabsPointer.Raw);
        Assert.Empty(trigger.Models);
        Assert.Empty(trigger.Hulls);
        Assert.Empty(trigger.Slabs);
    }

    private static LoadedXZone Open(DbLoadSession session, BaseAsset[] definitions)
    {
        byte[] file = AssetPackageFixture.FastFile(definitions, definitions);
        return session.DB_LoadXZone(file, file.Length, "entities.ff", DB_ZONE_GAME);
    }

    private static T Loaded<T>(LoadedXZone zone, XAssetType type) where T : BaseAsset =>
        Assert.IsType<T>(Assert.Single(zone.LoadedAssets, loaded => loaded.Asset?.SerializedAssetType == type).Asset);
}
