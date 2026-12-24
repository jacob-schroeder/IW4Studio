using IW4.Game.Assets.MapEnts;
using IW4.Game.Math;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using static IW4.Linker.Plans.MapEntsPlanStorage;

namespace IW4.Linker.Plans;

internal static class MapEntsPlanStorage
{
    public static void ValidateCommon(IReadOnlyList<byte>? entityBytes, string? entityText,
        int declaredEntityCount, MapTriggers? trigger, string fieldPrefix)
    {
        InvalidDataException Error(string reason) => new($"{fieldPrefix}.{reason}");
        InvalidDataException Missing(string field) => Error($"{field} cannot be null.");

        if (entityBytes == null) throw Missing("EntityStringBytes");
        if (declaredEntityCount < 0 || entityBytes.Count != declaredEntityCount)
            throw Error("NumEntityChars must equal the semantic entity-byte count.");
        if (entityBytes.Count > 0x4000000)
            throw Error("EntityStringBytes exceeds the native bounded size.");
        if (entityText != null)
        {
            int length = entityBytes.Count;
            while (length > 0 && entityBytes[length - 1] == 0) length--;
            if (entityText.Length != length)
                throw Error("EntityString does not match EntityStringBytes.");
            for (int i = 0; i < length; i++)
                if (entityText[i] != entityBytes[i])
                    throw Error("EntityString does not match EntityStringBytes.");
        }

        if (trigger == null) throw Missing("Trigger");
        var models = trigger.Models ?? throw Missing("Trigger.Models");
        var hulls = trigger.Hulls ?? throw Missing("Trigger.Hulls");
        var slabs = trigger.Slabs ?? throw Missing("Trigger.Slabs");
        if (models.Count != trigger.Count || hulls.Count != trigger.HullCount || slabs.Count != trigger.SlabCount)
            throw Error("Trigger counts must equal their semantic table counts.");

        for (int i = 0; i < models.Count; ++i)
        {
            var model = models[i] ?? throw Missing($"Trigger.Models[{i}]");
            if (model.FirstHull + (uint)model.HullCount > hulls.Count)
                throw Error($"Trigger.Models[{i}] hull range exceeds the hull table.");
        }
        for (int i = 0; i < hulls.Count; ++i)
        {
            var hull = hulls[i] ?? throw Missing($"Trigger.Hulls[{i}]");
            if (hull.Bounds == null) throw Missing($"Trigger.Hulls[{i}].Bounds");
            if (hull.FirstSlab + (uint)hull.SlabCount > slabs.Count)
                throw Error($"Trigger.Hulls[{i}] slab range exceeds the slab table.");
        }
        for (int i = 0; i < slabs.Count; ++i)
            if (slabs[i] == null) throw Missing($"Trigger.Slabs[{i}]");
    }

    public static bool IsEmptyCommon(IReadOnlyList<byte> entityBytes, int declaredEntityCount, MapTriggers trigger) =>
        entityBytes.Count == 0 && declaredEntityCount == 0 &&
        trigger.Count == 0 && trigger.HullCount == 0 && trigger.SlabCount == 0 &&
        trigger.Models.Count == 0 && trigger.Hulls.Count == 0 && trigger.Slabs.Count == 0;

    public static LinkStorageSymbol? CreateBytes(IReadOnlyList<byte> values, int alignment) =>
        values.Count != 0 ? LinkStorageSymbol.TakeOwnership(XFileBlockType.LARGE, values.ToArray(), alignment) : null;

    static LinkStorageSymbol? Table<T>(IReadOnlyList<T> rows, int stride, Action<LinkTemplateWriter,T> put)
    {
        if (rows.Count == 0) return null;
        var writer = new LinkTemplateWriter(checked(stride * rows.Count));
        foreach (var row in rows) put(writer, row);
        return LinkStorageSymbol.TakeOwnership(XFileBlockType.LARGE, writer.Complete(), 4);
    }

    public static LinkStorageSymbol? CreateModels(IReadOnlyList<TriggerModel> values) =>
        Table(values, TriggerModel.SerializedSize, (writer, model) =>
        {
            writer.WriteInt32(model.Contents);
            writer.WriteUInt16(model.HullCount);
            writer.WriteUInt16(model.FirstHull);
        });

    public static LinkStorageSymbol? CreateHulls(IReadOnlyList<TriggerHull> values) =>
        Table(values, TriggerHull.SerializedSize, (writer, hull) =>
        {
            WriteVec3(writer, hull.Bounds.MidPoint);
            WriteVec3(writer, hull.Bounds.HalfSize);
            writer.WriteInt32(hull.Contents);
            writer.WriteUInt16(hull.SlabCount);
            writer.WriteUInt16(hull.FirstSlab);
        });

    public static LinkStorageSymbol? CreateSlabs(IReadOnlyList<TriggerSlab> values) =>
        Table(values, TriggerSlab.SerializedSize, (writer, slab) =>
        {
            WriteVec3(writer, slab.Dir);
            WriteFloats(writer, slab.MidPoint, slab.HalfSize);
        });

    public static void WriteVec3(LinkTemplateWriter writer, Vec3 value) =>
        WriteFloats(writer, value.X, value.Y, value.Z);

    internal static void WriteFloats(LinkTemplateWriter writer, params ReadOnlySpan<float> values)
    {
        foreach (float value in values) writer.WriteSingle(value);
    }

    public static void WriteTriggerHeader(LinkTemplateWriter writer, MapTriggers trigger)
    {
        void Section(uint count)
        {
            writer.WriteUInt32(count);
            writer.Skip(4);
        }
        Section(trigger.Count);
        Section(trigger.HullCount);
        Section(trigger.SlabCount);
    }

    public static PresenceStorageLinkOperation Presence(LinkStorageSymbol owner, int pointerOffset,
        LinkStorageSymbol target, string fieldPath) =>
        new(new LinkStorageCell(owner, pointerOffset), LinkStorageView.Whole(target), fieldPath);

    internal static LinkStorageSymbol Build(IReadOnlyList<byte> text, int length, MapTriggers triggers,
        Func<LinkStorageSymbol, LinkOperation> name, MapEntsAsset? map = null, Func<LinkStorageSymbol?>? stages = null)
    {
        var entity = CreateBytes(text, 1);
        var models = CreateModels(triggers.Models);
        var hulls = CreateHulls(triggers.Hulls);
        var slabs = CreateSlabs(triggers.Slabs);
        var table = stages?.Invoke();
        var prefix = map == null ? "AddonMapEnts." : "MapEnts.";
        var writer = new LinkTemplateWriter(map == null ? AddonMapEntsAsset.SerializedSize : MapEntsAsset.SerializedSize);
        writer.Skip(8);
        writer.WriteInt32(length);
        WriteTriggerHeader(writer, triggers);
        if (map != null)
        {
            writer.Skip(4);
            writer.WriteByte(map.StageCount);
            if (map.Pad29To2B.Count > 0) writer.WriteBytes(map.Pad29To2B.ToArray());
            else writer.Skip(3);
        }
        return LinkStorageSymbol.SourceBytes(XFileBlockType.TEMP, writer.Complete(), 4, root =>
        {
            List<LinkOperation> ops = [name(root)];
            void Put(int offset, string field, LinkStorageSymbol? target)
            {
                if (target != null) ops.Add(Presence(root, offset, target, prefix + field));
            }
            Put(4, "EntityString", entity);
            Put(16, "Trigger.Models", models);
            Put(24, "Trigger.Hulls", hulls);
            Put(32, "Trigger.Slabs", slabs);
            Put(36, "Stages", table);
            return ops;
        });
    }
}

// Stage rows share one direct array, while each stage name retains its own
// XString occurrence in row order.
internal sealed class MapEntsLinkPlan : AssetLinkPlan
{
    internal override LinkStorageSymbol Root { get; }

    MapEntsLinkPlan(AssetKey key, string name, MapEntsAsset map, LinkAssetFreezeScope scope)
        : base(key, name, scope.FreezeProviderName(name, 0, "Asset.Name")) =>
        Root = Build(map.EntityStringBytes, map.NumEntityChars, map.Trigger, owner => NameOperation(owner, 0),
            map, () => StageTable(map.Stages, scope));

    static LinkStorageSymbol? StageTable(IReadOnlyList<Stage> rows, LinkAssetFreezeScope scope)
    {
        if (rows.Count == 0) return null;
        var writer = new LinkTemplateWriter(checked(Stage.SerializedSize * rows.Count));
        var names = new List<(int Offset, LinkStorageSymbol Symbol, string Path)>();
        for (int i = 0; i < rows.Count; ++i)
        {
            var stage = rows[i];
            var path = $"MapEnts.Stages[{i}].StageName";
            if (scope.FreezeOptionalXString(stage.StageName, stage.StageNamePointer.Untyped, path) is {} text)
                names.Add((checked(i * Stage.SerializedSize), text, path));
            writer.Skip(4);
            WriteVec3(writer, stage.Origin);
            writer.WriteUInt16(stage.TriggerIndex);
            writer.WriteByte(stage.SunPrimaryLightIndex);
            writer.WriteByte(stage.Pad13);
        }
        return LinkStorageSymbol.SourceBytes(XFileBlockType.LARGE, writer.Complete(), 4,
            owner => names.Select(entry => XStringOperation(owner, entry.Offset, entry.Symbol, entry.Path)));
    }

    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        MapEntsAsset definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ValidateCommon(definition.EntityStringBytes, definition.EntityString, definition.NumEntityChars, definition.Trigger, "MapEnts");
        if (definition.Stages == null) throw new InvalidDataException("MapEnts.Stages cannot be null.");
        if (definition.Stages.Count != definition.StageCount)
            throw new InvalidDataException("MapEnts.StageCount must equal the semantic stage count.");
        if (definition.Pad29To2B is not { Count: 0 or 3 })
            throw new InvalidDataException("MapEnts.Pad29To2B must contain zero or three bytes.");
        for (int i = 0; i < definition.Stages.Count; ++i)
            if (definition.Stages[i] == null) throw new InvalidDataException($"MapEnts.Stages[{i}] cannot be null.");

        if (!originalSerializedName.StartsWith(','))
            return new MapEntsLinkPlan(key, originalSerializedName, definition, freeze);
        if (!IsEmptyCommon(definition.EntityStringBytes, definition.NumEntityChars, definition.Trigger) ||
            definition.Stages.Count > 0 || definition.Pad29To2B.Any(value => value != 0))
            throw new InvalidDataException("A comma-prefixed MapEnts provider must have a zeroed reference body.");
        return ExternalAssetLinkPlan.Create(key, XAssetType.MapEnts, originalSerializedName, freeze);
    }
}

internal sealed class AddonMapEntsLinkPlan : AssetLinkPlan
{
    internal override LinkStorageSymbol Root { get; }

    AddonMapEntsLinkPlan(AssetKey key, string name, AddonMapEntsAsset map, LinkAssetFreezeScope scope)
        : base(key, name, scope.FreezeProviderName(name, 0, "Asset.Name")) =>
        Root = Build(map.EntityStringBytes, map.NumEntityChars, map.Trigger, owner => NameOperation(owner, 0));

    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        AddonMapEntsAsset definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ValidateCommon(definition.EntityStringBytes, definition.EntityString, definition.NumEntityChars, definition.Trigger, "AddonMapEnts");
        if (!originalSerializedName.StartsWith(','))
            return new AddonMapEntsLinkPlan(key, originalSerializedName, definition, freeze);
        if (!IsEmptyCommon(definition.EntityStringBytes, definition.NumEntityChars, definition.Trigger))
            throw new InvalidDataException("A comma-prefixed AddonMapEnts provider must have a zeroed reference body.");
        return ExternalAssetLinkPlan.Create(key, XAssetType.AddonMapEnts, originalSerializedName, freeze);
    }
}
