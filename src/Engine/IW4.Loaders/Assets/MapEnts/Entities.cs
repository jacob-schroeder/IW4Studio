using System.Text;
using IW4.Game.Assets.MapEnts;
using IW4.Game.IO;
using IW4.Game.Math;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Loaders.Database;
using IW4.Runtime.Database;
using static IW4.Loaders.Assets.MapInput;

namespace IW4.Loaders.Assets.MapEnts;

// PS3 loads trigger arrays inline in LARGE. There is no known packed-offset path for these arrays.
public sealed class MapTriggersLoader
{
    public MapTriggers ReadHeader(FastFileCursor cursor, DbLoadExecutionContext context)
    {
        XPointer<T[]> ArrayPointer<T>() => context.PointerReader.ReadPointer<T[]>(cursor, XPointerResolutionMode.Direct);
        return new()
        {
            Count = cursor.ReadUInt32(), ModelsPointer = ArrayPointer<TriggerModel>(),
            HullCount = cursor.ReadUInt32(), HullsPointer = ArrayPointer<TriggerHull>(),
            SlabCount = cursor.ReadUInt32(), SlabsPointer = ArrayPointer<TriggerSlab>()
        };
    }

    public MapTriggers LoadPayloads(FastFileCursor cursor, MapTriggers trigger, DbLoadExecutionContext context)
    {
        var input = new MapInput(cursor, context);
        T[] Table<T>(uint length, string countField, XPointer<T[]> pointer, string member, int stride,
            Func<FastFileCursor, T> read)
        {
            if (length > int.MaxValue)
                throw new InvalidDataException($"MapTriggers.{countField} exceeds Int32: 0x{length:X8}.");
            return input.Records(pointer, "MapTriggers." + member, (int)length, stride, read, "MapTriggers path");
        }

        return new()
        {
            Count = trigger.Count, ModelsPointer = trigger.ModelsPointer,
            Models = Table(trigger.Count, "count", trigger.ModelsPointer, "models", TriggerModel.SerializedSize,
                row => new TriggerModel
                {
                    Contents = row.ReadInt32(), HullCount = row.ReadUInt16(), FirstHull = row.ReadUInt16()
                }),
            HullCount = trigger.HullCount, HullsPointer = trigger.HullsPointer,
            Hulls = Table(trigger.HullCount, "hullCount", trigger.HullsPointer, "hulls", TriggerHull.SerializedSize,
                row => new TriggerHull
                {
                    Bounds = new Bounds { MidPoint = Vector(row), HalfSize = Vector(row) },
                    Contents = row.ReadInt32(), SlabCount = row.ReadUInt16(), FirstSlab = row.ReadUInt16()
                }),
            SlabCount = trigger.SlabCount, SlabsPointer = trigger.SlabsPointer,
            Slabs = Table(trigger.SlabCount, "slabCount", trigger.SlabsPointer, "slabs", TriggerSlab.SerializedSize,
                row => new TriggerSlab
                {
                    Dir = Vector(row), MidPoint = row.ReadSingle(), HalfSize = row.ReadSingle()
                })
        };
    }
}

file sealed class Entities(FastFileCursor source, DbLoadExecutionContext db)
{
    readonly MapTriggersLoader triggers = new();
    internal readonly MapInput Input = new(source, db);
    internal readonly int Offset = source.Offset;

    internal (XPointer<string> Name, XPointer<byte[]> Text, int Count, MapTriggers Trigger)
        Header(FastFileCursor root) =>
        (Input.Direct<string>(root), Input.Direct<byte[]>(root), root.ReadInt32(), triggers.ReadHeader(root, db));

    internal (string? Name, byte[] Bytes, string? Text, MapTriggers Trigger) Load(
        (XPointer<string> Name, XPointer<byte[]> Text, int Count, MapTriggers Trigger) header, bool addon)
    {
        var name = Input.Text(header.Name);
        var bytes = Input.Inline(header.Text.Untyped, addon ? "AddonMapEnts.entityString" : "MapEnts.entityString",
            header.Count, 1, 1, out _, addon ? null : "MapEnts body");
        var trigger = triggers.LoadPayloads(source, header.Trigger, db);
        return (name, bytes, bytes.Length == 0 ? null : Encoding.Latin1.GetString(bytes).TrimEnd('\0'), trigger);
    }

    internal Stage[] Stages(XPointer<Stage[]> pointer, byte count)
    {
        return Input.Records(pointer, "MapEnts.stages", count, Stage.SerializedSize, row =>
        {
            var namePointer = Input.Direct<string>(row);
            return new Stage
            {
                StageNamePointer = namePointer, StageName = Input.Text(namePointer), Origin = Vector(row),
                TriggerIndex = row.ReadUInt16(), SunPrimaryLightIndex = row.ReadByte(), Pad13 = row.ReadByte()
            };
        });
    }
}

// Stage the 0x2C-byte root in TEMP. Read the name, entity bytes, triggers, stage rows and stage names
// from LARGE in that order.
public sealed class MapEntsLoader() : XAssetLoader<MapEntsAsset>(XAssetType.MapEnts, MapEntsAsset.SerializedSize, "MapEnts")
{
    protected override MapEntsAsset? HandleUnresolvedReference(XPointerReference pointer,
        DbLoadExecutionContext context, bool requireAsset) =>
        requireAsset ? base.HandleUnresolvedReference(pointer, context, true) : null;

    protected override MapEntsAsset ReadBody(FastFileCursor cursor, XBlockAddress expectedRootAddress,
        DbLoadExecutionContext context)
    {
        var entities = new Entities(cursor, context);
        var root = entities.Input.Root(expectedRootAddress, SerializedSize, AssetName);
        var header = entities.Header(root);
        var stagesPointer = entities.Input.Direct<Stage[]>(root);
        var stageCount = root.ReadByte();
        var padding = root.ReadBytes(3);
        Size(AssetName, root.Offset, SerializedSize);

        using var block = entities.Input.Enter();
        var content = entities.Load(header, addon: false);
        return new()
        {
            Offset = entities.Offset, RuntimeAddress = expectedRootAddress, NamePointer = header.Name,
            Name = content.Name, EntityStringPointer = header.Text, EntityStringBytes = content.Bytes,
            EntityString = content.Text, NumEntityChars = header.Count, Trigger = content.Trigger,
            StagesPointer = stagesPointer, Stages = entities.Stages(stagesPointer, stageCount),
            StageCount = stageCount, Pad29To2B = padding
        };
    }
}

// The 0x24-byte root is staged in TEMP. Its name, entity bytes, and trigger payloads follow in LARGE.
public sealed class AddonMapEntsLoader() : XAssetLoader<AddonMapEntsAsset>(
    XAssetType.AddonMapEnts, AddonMapEntsAsset.SerializedSize, "AddonMapEnts")
{
    protected override AddonMapEntsAsset ReadBody(FastFileCursor cursor, XBlockAddress expectedRootAddress,
        DbLoadExecutionContext context)
    {
        var entities = new Entities(cursor, context);
        var root = entities.Input.Root(expectedRootAddress, SerializedSize, AssetName);
        var header = entities.Header(root);
        Size(AssetName, root.Offset, SerializedSize);

        using var block = entities.Input.Enter();
        var content = entities.Load(header, addon: true);
        return new()
        {
            Offset = entities.Offset, RuntimeAddress = expectedRootAddress, NamePointer = header.Name,
            Name = content.Name, EntityStringPointer = header.Text, EntityStringBytes = content.Bytes,
            EntityString = content.Text, NumEntityChars = header.Count, Trigger = content.Trigger
        };
    }
}
