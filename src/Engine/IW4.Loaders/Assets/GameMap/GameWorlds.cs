using IW4.Game.Assets.GameMap;
using IW4.Game.IO;
using IW4.Game.Pointers;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;
using IW4.Loaders.Database;
using IW4.Runtime.Database;
using static IW4.Loaders.Assets.MapInput;

namespace IW4.Loaders.Assets.GameMap;

public sealed class GameWorldMpLoader() : XAssetLoader<GameWorldMpAsset>(
    XAssetType.GameMapMp, GameWorldMpAsset.SerializedSize, "GameWorldMp")
{
    protected override bool ValidatePackedPointerRange => false;

    protected override GameWorldMpAsset ReadBody(FastFileCursor cursor, XBlockAddress expectedRootAddress,
        DbLoadExecutionContext context)
    {
        var map = new MapInput(cursor, context);
        int start = cursor.Offset;
        var root = map.Root(expectedRootAddress, SerializedSize, AssetName);
        var name = map.Direct<string>(root);
        var glass = map.Presence<GGlassData>(root);
        Size(AssetName, root.Offset, SerializedSize);

        using var block = map.Enter();
        return new()
        {
            Offset = start, RuntimeAddress = expectedRootAddress, NamePointer = name, Name = map.Text(name),
            GlassDataPointer = glass,
            GlassData = new GGlassDataLoader().LoadFromPointer(cursor, glass, context, "GameWorldMp.glassData")
        };
    }
}

public sealed class GameWorldSpLoader() : XAssetLoader<GameWorldSpAsset>(
    XAssetType.GameMapSp, GameWorldSpAsset.SerializedSize, "GameWorldSp")
{
    readonly VehicleTrackLoader tracks = new();
    readonly PathDataLoader paths = new();

    protected override GameWorldSpAsset ReadBody(FastFileCursor cursor, XBlockAddress expectedRootAddress,
        DbLoadExecutionContext context)
    {
        var map = new MapInput(cursor, context);
        int start = cursor.Offset;
        var root = map.Root(expectedRootAddress, SerializedSize, AssetName);
        var name = map.Direct<string>(root);
        var path = paths.ReadHeader(root, context);
        var track = tracks.ReadHeader(root, context);
        var glass = map.Presence<GGlassData>(root);
        Size(AssetName, root.Offset, SerializedSize);

        using var block = map.Enter();
        return new()
        {
            Offset = start, RuntimeAddress = expectedRootAddress, NamePointer = name, Name = map.Text(name),
            Path = paths.LoadPayloads(cursor, path, context), VehicleTrack = tracks.LoadPayloads(cursor, track, context),
            GlassDataPointer = glass,
            GlassData = new GGlassDataLoader().LoadFromPointer(cursor, glass, context, "GameWorldSp.glassData")
        };
    }
}

public sealed class GGlassDataLoader
{
    static void Check(int count, string field)
    {
        if (count is < 0 or > 0x100000)
            throw new InvalidDataException($"{field} has invalid count {count}.");
    }

    public GGlassData? LoadFromPointer(FastFileCursor cursor, XPointer<GGlassData> pointer,
        DbLoadExecutionContext context, string memberName)
    {
        if (pointer.Raw == 0)
            return null;
        var input = new MapInput(cursor, context);
        var blocks = context.Blocks;
        const string label = "G_GlassData";

        // Each nonzero cell signals an inline record, even if it resembles a packed offset.
        XBlockAddress Patch(XPointerReference ptr, int alignment, string field)
        {
            var cell = ptr.CellAddress ?? throw new InvalidDataException($"{field} pointer has no destination cell.");
            blocks.AlignCurrent(alignment);
            var target = blocks.CurrentAddress;
            blocks.WriteInt32(cell, XPointerCodec.Encode(target));
            return target;
        }

        T[] Read<T>(XPointer<T[]> ptr, int count, int width, string field,
            Func<FastFileCursor,XBlockAddress,T> item)
        {
            Check(count, field);
            if (ptr.Raw == 0)
            {
                RequireEmpty(field, count);
                _ = blocks.CurrentAddress;
                return new T[count];
            }
            var target = Patch(ptr.Untyped, width == 2 ? 2 : 4, field);
            var data = blocks.Load(cursor, checked(width * count), out var start);
            if (start != target)
                throw new InvalidDataException($"{field} patched to {target}, but loaded at {start}.");
            return Rows(count, new(data, start), row => item(row, start));
        }

        var location = Patch(pointer.Untyped, 4, memberName);
        var header = input.Root(location, GGlassData.SerializedSize, label);
        var pieces = input.Presence<GGlassPiece[]>(header);
        int pieceCount = header.ReadInt32();
        ushort weaken = header.ReadUInt16(), destroy = header.ReadUInt16();
        int nameCount = header.ReadInt32();
        var names = input.Presence<GGlassName[]>(header);
        var pad = header.ReadBytes(108);
        Size(label, header.Offset, GGlassData.SerializedSize);
        Check(pieceCount, label + ".pieceCount");
        Check(nameCount, label + ".glassNameCount");

        int index = 0;
        GGlassName Name(FastFileCursor row, XBlockAddress baseAddress)
        {
            var field = $"G_GlassData.glassNames[{index++}]";
            var address = baseAddress.Add(row.Offset);
            var text = input.Direct<string>(row);
            var cell = address.Add(4);
            var script = context.ZoneScriptStrings.Resolve(row.ReadUInt16(), cell, field + ".name");
            blocks.WriteUInt16(cell, script.RuntimeHandle.Value);
            var count = row.ReadUInt16();
            var indices = input.Presence<ushort[]>(row);
            return new()
            {
                Offset = address.Offset, NameStrPointer = text, NameStr = input.Text(text),
                Name = script, PieceCount = count, PieceIndicesPointer = indices,
                PieceIndices = Read(indices, count, 2, field + ".pieceIndices", (row, _) => row.ReadUInt16())
            };
        }

        return new()
        {
            Offset = location.Offset, GlassPiecesPointer = pieces, PieceCount = pieceCount,
            DamageToWeaken = weaken, DamageToDestroy = destroy, GlassNameCount = nameCount,
            GlassNamesPointer = names, Pad14To7F = pad,
            GlassPieces = Read(pieces, pieceCount, GGlassPiece.SerializedSize, label + ".glassPieces",
                (row, baseAddress) => new GGlassPiece
                {
                    Offset = baseAddress.Add(row.Offset).Offset, DamageTaken = row.ReadUInt16(), CollapseTime = row.ReadUInt16(),
                    LastStateChangeTime = row.ReadInt32(), ImpactDirection = row.ReadByte(),
                    ImpactPositionX = row.ReadByte(), ImpactPositionY = row.ReadByte(), Reserved0B = row.ReadByte()
                }),
            GlassNames = Read(names, nameCount, GGlassName.SerializedSize, label + ".glassNames", Name)
        };
    }
}
