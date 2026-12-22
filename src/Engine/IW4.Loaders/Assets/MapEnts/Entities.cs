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
        T[] Table<T>(uint length, string countField, XPointer<T[]> ptr, string member, int stride,
            Func<FastFileCursor,T> read)
        {
            if (length > int.MaxValue)
                throw new InvalidDataException($"MapTriggers.{countField} exceeds Int32: 0x{length:X8}.");
            return input.Records(ptr, "MapTriggers." + member, (int)length, stride, read, "MapTriggers path");
        }

        var t = trigger;
        return new()
        {
            Count = t.Count, ModelsPointer = t.ModelsPointer,
            Models = Table(t.Count, "count", t.ModelsPointer, "models", TriggerModel.SerializedSize,
                r => new TriggerModel { Contents = r.ReadInt32(), HullCount = r.ReadUInt16(), FirstHull = r.ReadUInt16() }),
            HullCount = t.HullCount, HullsPointer = t.HullsPointer,
            Hulls = Table(t.HullCount, "hullCount", t.HullsPointer, "hulls", TriggerHull.SerializedSize,
                r => new TriggerHull
                {
                    Bounds = new Bounds { MidPoint = Vector(r), HalfSize = Vector(r) },
                    Contents = r.ReadInt32(), SlabCount = r.ReadUInt16(), FirstSlab = r.ReadUInt16()
                }),
            SlabCount = t.SlabCount, SlabsPointer = t.SlabsPointer,
            Slabs = Table(t.SlabCount, "slabCount", t.SlabsPointer, "slabs", TriggerSlab.SerializedSize,
                r => new TriggerSlab { Dir = Vector(r), MidPoint = r.ReadSingle(), HalfSize = r.ReadSingle() })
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
        return Input.Records(pointer, "MapEnts.stages", count, Stage.SerializedSize, r =>
        {
            var name = Input.Direct<string>(r);
            return new Stage
            {
                StageNamePointer = name, StageName = Input.Text(name), Origin = Vector(r),
                TriggerIndex = r.ReadUInt16(), SunPrimaryLightIndex = r.ReadByte(), Pad13 = r.ReadByte()
            };
        });
    }
}

public sealed class MapEntsLoader() : XAssetLoader<MapEntsAsset>(XAssetType.MapEnts, MapEntsAsset.SerializedSize, "MapEnts")
{
    protected override MapEntsAsset? HandleUnresolvedReference(XPointerReference pointer,
        DbLoadExecutionContext context, bool requireAsset) =>
        requireAsset ? base.HandleUnresolvedReference(pointer, context, true) : null;

    protected override MapEntsAsset ReadBody(FastFileCursor cursor, XBlockAddress expectedRootAddress,
        DbLoadExecutionContext context)
    {
        var e = new Entities(cursor, context);
        var root = e.Input.Root(expectedRootAddress, SerializedSize, AssetName);
        var header = e.Header(root);
        var stages = e.Input.Direct<Stage[]>(root);
        var n = root.ReadByte();
        var padding = root.ReadBytes(3);
        Size(AssetName, root.Offset, SerializedSize);

        using var block = e.Input.Enter();
        var content = e.Load(header, false);
        return new()
        {
            Offset = e.Offset, RuntimeAddress = expectedRootAddress, NamePointer = header.Name,
            Name = content.Name, EntityStringPointer = header.Text, EntityStringBytes = content.Bytes,
            EntityString = content.Text, NumEntityChars = header.Count, Trigger = content.Trigger,
            StagesPointer = stages, Stages = e.Stages(stages, n), StageCount = n, Pad29To2B = padding
        };
    }
}

public sealed class AddonMapEntsLoader() : XAssetLoader<AddonMapEntsAsset>(
    XAssetType.AddonMapEnts, AddonMapEntsAsset.SerializedSize, "AddonMapEnts")
{
    protected override AddonMapEntsAsset ReadBody(FastFileCursor cursor, XBlockAddress expectedRootAddress,
        DbLoadExecutionContext context)
    {
        var e = new Entities(cursor, context);
        var root = e.Input.Root(expectedRootAddress, SerializedSize, AssetName);
        var header = e.Header(root);
        Size(AssetName, root.Offset, SerializedSize);

        using var block = e.Input.Enter();
        var content = e.Load(header, true);
        return new()
        {
            Offset = e.Offset, RuntimeAddress = expectedRootAddress, NamePointer = header.Name,
            Name = content.Name, EntityStringPointer = header.Text, EntityStringBytes = content.Bytes,
            EntityString = content.Text, NumEntityChars = header.Count, Trigger = content.Trigger
        };
    }
}
