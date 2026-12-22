using System.Text;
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
        if (entityText != null && entityText != Encoding.Latin1.GetString(entityBytes.ToArray()).TrimEnd('\0'))
            throw Error("EntityString does not match EntityStringBytes.");

        if (trigger == null) throw Missing("Trigger");
        var models = trigger.Models ?? throw Missing("Trigger.Models");
        var hulls = trigger.Hulls ?? throw Missing("Trigger.Hulls");
        var slabs = trigger.Slabs ?? throw Missing("Trigger.Slabs");
        if (models.Count != trigger.Count || hulls.Count != trigger.HullCount || slabs.Count != trigger.SlabCount)
            throw Error("Trigger counts must equal their semantic table counts.");

        for (int i = 0; i < models.Count; ++i)
        {
            var m = models[i] ?? throw Missing($"Trigger.Models[{i}]");
            if (m.FirstHull + (uint)m.HullCount > hulls.Count)
                throw Error($"Trigger.Models[{i}] hull range exceeds the hull table.");
        }
        for (int i = 0; i < hulls.Count; ++i)
        {
            var h = hulls[i] ?? throw Missing($"Trigger.Hulls[{i}]");
            if (h.Bounds == null) throw Missing($"Trigger.Hulls[{i}].Bounds");
            if (h.FirstSlab + (uint)h.SlabCount > slabs.Count)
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
        values.Count != 0 ? LinkStorageSymbol.SourceBytes(XFileBlockType.LARGE, values.ToArray(), alignment) : null;

    static LinkStorageSymbol? Table<T>(IReadOnlyList<T> rows, int stride, Action<LinkTemplateWriter,T> put)
    {
        if (rows.Count == 0) return null;
        var w = new LinkTemplateWriter(checked(stride * rows.Count));
        foreach (var row in rows) put(w, row);
        return LinkStorageSymbol.SourceBytes(XFileBlockType.LARGE, w.Complete(), 4);
    }

    public static LinkStorageSymbol? CreateModels(IReadOnlyList<TriggerModel> values) =>
        Table(values, TriggerModel.SerializedSize, (w, m) =>
        {
            w.WriteInt32(m.Contents);
            w.WriteUInt16(m.HullCount);
            w.WriteUInt16(m.FirstHull);
        });

    public static LinkStorageSymbol? CreateHulls(IReadOnlyList<TriggerHull> values) =>
        Table(values, TriggerHull.SerializedSize, (w, h) =>
        {
            WriteVec3(w, h.Bounds.MidPoint);
            WriteVec3(w, h.Bounds.HalfSize);
            w.WriteInt32(h.Contents);
            w.WriteUInt16(h.SlabCount);
            w.WriteUInt16(h.FirstSlab);
        });

    public static LinkStorageSymbol? CreateSlabs(IReadOnlyList<TriggerSlab> values) =>
        Table(values, TriggerSlab.SerializedSize, (w, s) =>
        {
            WriteVec3(w, s.Dir);
            WriteFloats(w, s.MidPoint, s.HalfSize);
        });

    public static void WriteVec3(LinkTemplateWriter writer, Vec3 value) =>
        WriteFloats(writer, value.X, value.Y, value.Z);

    internal static void WriteFloats(LinkTemplateWriter w, params ReadOnlySpan<float> values)
    {
        foreach (float f in values) w.WriteSingle(f);
    }

    public static void WriteTriggerHeader(LinkTemplateWriter writer, MapTriggers trigger)
    {
        void Section(uint n)
        {
            writer.WriteUInt32(n);
            writer.Skip(4);
        }
        Section(trigger.Count);
        Section(trigger.HullCount);
        Section(trigger.SlabCount);
    }

    public static PresenceStorageLinkOperation Presence(LinkStorageSymbol owner, int pointerOffset,
        LinkStorageSymbol target, string fieldPath) =>
        new(new LinkStorageCell(owner, pointerOffset), LinkStorageView.Whole(target), fieldPath);

    internal static LinkStorageSymbol Build(IReadOnlyList<byte> text, int length, MapTriggers t,
        Func<LinkStorageSymbol, LinkOperation> name, MapEntsAsset? map = null, Func<LinkStorageSymbol?>? stages = null)
    {
        var entity = CreateBytes(text, 1);
        var models = CreateModels(t.Models);
        var hulls = CreateHulls(t.Hulls);
        var slabs = CreateSlabs(t.Slabs);
        var table = stages?.Invoke();
        var prefix = map == null ? "AddonMapEnts." : "MapEnts.";
        var w = new LinkTemplateWriter(map == null ? AddonMapEntsAsset.SerializedSize : MapEntsAsset.SerializedSize);
        w.Skip(8);
        w.WriteInt32(length);
        WriteTriggerHeader(w, t);
        if (map != null)
        {
            w.Skip(4);
            w.WriteByte(map.StageCount);
            if (map.Pad29To2B.Count > 0) w.WriteBytes(map.Pad29To2B.ToArray());
            else w.Skip(3);
        }
        return LinkStorageSymbol.SourceBytes(XFileBlockType.TEMP, w.Complete(), 4, root =>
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

internal sealed class MapEntsLinkPlan : AssetLinkPlan
{
    internal override LinkStorageSymbol Root { get; }

    MapEntsLinkPlan(AssetKey key, string name, MapEntsAsset map, LinkAssetFreezeScope scope)
        : base(key, name, scope.FreezeProviderName(name, 0, "Asset.Name")) =>
        Root = Build(map.EntityStringBytes, map.NumEntityChars, map.Trigger, r => NameOperation(r, 0),
            map, () => StageTable(map.Stages, scope));

    static LinkStorageSymbol? StageTable(IReadOnlyList<Stage> rows, LinkAssetFreezeScope scope)
    {
        if (rows.Count == 0) return null;
        var w = new LinkTemplateWriter(checked(Stage.SerializedSize * rows.Count));
        var names = new List<(int Offset, LinkStorageSymbol Symbol, string Path)>();
        for (int i = 0; i < rows.Count; ++i)
        {
            var s = rows[i];
            var path = $"MapEnts.Stages[{i}].StageName";
            if (scope.FreezeOptionalXString(s.StageName, s.StageNamePointer.Untyped, path) is {} text)
                names.Add((checked(i * Stage.SerializedSize), text, path));
            w.Skip(4);
            WriteVec3(w, s.Origin);
            w.WriteUInt16(s.TriggerIndex);
            w.WriteByte(s.SunPrimaryLightIndex);
            w.WriteByte(s.Pad13);
        }
        return LinkStorageSymbol.SourceBytes(XFileBlockType.LARGE, w.Complete(), 4,
            owner => names.Select(n => XStringOperation(owner, n.Offset, n.Symbol, n.Path)));
    }

    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        MapEntsAsset definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var m = definition;
        ValidateCommon(m.EntityStringBytes, m.EntityString, m.NumEntityChars, m.Trigger, "MapEnts");
        if (m.Stages == null) throw new InvalidDataException("MapEnts.Stages cannot be null.");
        if (m.Stages.Count != m.StageCount)
            throw new InvalidDataException("MapEnts.StageCount must equal the semantic stage count.");
        if (m.Pad29To2B is not { Count: 0 or 3 })
            throw new InvalidDataException("MapEnts.Pad29To2B must contain zero or three bytes.");
        for (int i = 0; i < m.Stages.Count; ++i)
            if (m.Stages[i] == null) throw new InvalidDataException($"MapEnts.Stages[{i}] cannot be null.");

        if (!originalSerializedName.StartsWith(','))
            return new MapEntsLinkPlan(key, originalSerializedName, m, freeze);
        if (!IsEmptyCommon(m.EntityStringBytes, m.NumEntityChars, m.Trigger) ||
            m.Stages.Count > 0 || m.Pad29To2B.Any(b => b != 0))
            throw new InvalidDataException("A comma-prefixed MapEnts provider must have a zeroed reference body.");
        return ExternalAssetLinkPlan.Create(key, XAssetType.MapEnts, originalSerializedName, freeze);
    }
}

internal sealed class AddonMapEntsLinkPlan : AssetLinkPlan
{
    internal override LinkStorageSymbol Root { get; }

    AddonMapEntsLinkPlan(AssetKey key, string name, AddonMapEntsAsset map, LinkAssetFreezeScope scope)
        : base(key, name, scope.FreezeProviderName(name, 0, "Asset.Name")) =>
        Root = Build(map.EntityStringBytes, map.NumEntityChars, map.Trigger, r => NameOperation(r, 0));

    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        AddonMapEntsAsset definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var m = definition;
        ValidateCommon(m.EntityStringBytes, m.EntityString, m.NumEntityChars, m.Trigger, "AddonMapEnts");
        if (!originalSerializedName.StartsWith(','))
            return new AddonMapEntsLinkPlan(key, originalSerializedName, m, freeze);
        if (!IsEmptyCommon(m.EntityStringBytes, m.NumEntityChars, m.Trigger))
            throw new InvalidDataException("A comma-prefixed AddonMapEnts provider must have a zeroed reference body.");
        return ExternalAssetLinkPlan.Create(key, XAssetType.AddonMapEnts, originalSerializedName, freeze);
    }
}
