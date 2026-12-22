using static System.Buffers.Binary.BinaryPrimitives;
using IW4.Game.Assets;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.Leaderboard;
using IW4.Game.Assets.Localize;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.Menu;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.RawFile;
using IW4.Game.Assets.Sound;
using IW4.Game.Assets.StringTable;
using IW4.Game.Assets.StructuredData;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Assets.Tracer;
using IW4.Game.Assets.Weapon;
using IW4.Game.Assets.XModel;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Runtime.Assets;
using IW4.Runtime.Database;

namespace IW4.Loaders.Database;

public partial class DbLoadExecutionContext
{
    protected static XBlockAddress Staging(BaseAsset asset, string kind) =>
        asset.StagingAddress ?? throw MissingStaging(kind);

    static InvalidDataException MissingStaging(string kind) =>
        new($"{kind} has no staging block address for DB_AddXAsset canonicalization.");

    // Use the common canonical path only when the native pool copy equals the serialized root.
    public TAsset DB_AddXAsset<TAsset>(XAssetType serializedType, string? name, TAsset asset,
        ProviderRegistrationOccurrence providerRegistration) where TAsset : BaseAsset
    {
        var spec = XAssetTypeRuntimeMetadataCatalog.Get(serializedType);
        if (!spec.HasCanonicalRegistration)
            throw new InvalidOperationException($"Serialized XAsset type {serializedType} has no canonical pool registration.");
        if (spec.SerializedRootSize != spec.NativePoolCopySize)
            throw new InvalidOperationException($"{serializedType} requires a dedicated DB_AddXAsset implementation because its native pool copy is 0x{spec.NativePoolCopySize:X} bytes while its serialized root is 0x{spec.SerializedRootSize:X} bytes.");

        var start = asset.StagingAddress ?? throw MissingStaging(serializedType.ToString());
        var root = Blocks.ReadBytes(start, spec.SerializedRootSize);
        var result = RegisterAsset(serializedType, spec.CanonicalType, name, asset, start, root,
            providerRegistration, out _, Blocks);
        return result.Asset as TAsset ?? throw new InvalidDataException(
            $"Canonical {spec.CanonicalType} asset '{result.Name}' has managed type {result.Asset.GetType().Name}, expected {typeof(TAsset).Name}.");
    }

    XAssetPoolEntry Store(BaseAsset asset, XAssetType type, int size,
        ProviderRegistrationOccurrence source, out bool added, string? label = null)
    {
        var start = asset.StagingAddress ?? throw MissingStaging(label ?? type.ToString());
        var bytes = Blocks.ReadBytes(start, size);
        return RegisterAsset(type, type, asset.SerializedAssetName, asset, start, bytes, source, out added, Blocks);
    }

    T Root<T>(T asset, XAssetType type, int size, ProviderRegistrationOccurrence source,
        string? label = null) where T : BaseAsset => (T)Store(asset, type, size, source, out _, label).Asset;

    public LeaderboardDefAsset DB_AddXAsset(LeaderboardDefAsset leaderboard, ProviderRegistrationOccurrence providerRegistration) =>
        Root(leaderboard, XAssetType.LeaderboardDef, LeaderboardDefAsset.SerializedSize, providerRegistration);
    public LeaderboardDefAsset? ResolveLeaderboardDef(XPointerReference pointer) =>
        Lookup<LeaderboardDefAsset>(pointer, XAssetType.LeaderboardDef);

    public LocalizeAsset DB_AddXAsset(LocalizeAsset localize, ProviderRegistrationOccurrence providerRegistration) =>
        Root(localize, XAssetType.Localize, LocalizeAsset.SerializedSize, providerRegistration);
    public LocalizeAsset? ResolveLocalize(XPointerReference pointer) => Lookup<LocalizeAsset>(pointer, XAssetType.Localize);

    public MenuFileAsset DB_AddXAsset(MenuFileAsset menuFile, ProviderRegistrationOccurrence providerRegistration) =>
        Root(menuFile, XAssetType.MenuFile, MenuFileAsset.SerializedSize, providerRegistration);
    public MenuFileAsset? ResolveMenuFile(XPointerReference pointer) => Lookup<MenuFileAsset>(pointer, XAssetType.MenuFile);

    public PhysPresetAsset DB_AddXAsset(PhysPresetAsset physPreset, ProviderRegistrationOccurrence providerRegistration) =>
        Root(physPreset, XAssetType.PhysPreset, PhysPresetAsset.SerializedSize, providerRegistration);
    public PhysPresetAsset? ResolvePhysPreset(XPointerReference pointer) => Lookup<PhysPresetAsset>(pointer, XAssetType.PhysPreset);

    public RawFileAsset DB_AddXAsset(RawFileAsset rawFile, ProviderRegistrationOccurrence providerRegistration) =>
        Root(rawFile, XAssetType.RawFile, RawFileAsset.SerializedSize, providerRegistration);
    public RawFileAsset? ResolveRawFile(XPointerReference pointer) => Lookup<RawFileAsset>(pointer, XAssetType.RawFile);

    public SndCurve DB_AddXAsset(SndCurve sndCurve, ProviderRegistrationOccurrence providerRegistration) =>
        Root(sndCurve, XAssetType.SndCurve, SndCurve.SerializedSize, providerRegistration);
    public SndCurve? ResolveSndCurve(XPointerReference pointer) => Lookup<SndCurve>(pointer, XAssetType.SndCurve);

    public StringTableAsset DB_AddXAsset(StringTableAsset stringTable, ProviderRegistrationOccurrence providerRegistration) =>
        Root(stringTable, XAssetType.StringTable, StringTableAsset.SerializedSize, providerRegistration);
    public StringTableAsset? ResolveStringTable(XPointerReference pointer) => Lookup<StringTableAsset>(pointer, XAssetType.StringTable);

    public StructuredDataDefSetAsset DB_AddXAsset(StructuredDataDefSetAsset defSet, ProviderRegistrationOccurrence providerRegistration) =>
        Root(defSet, XAssetType.StructuredDataDef, StructuredDataDefSetAsset.SerializedSize, providerRegistration, "StructuredDataDefSet");
    public StructuredDataDefSetAsset? ResolveStructuredDataDefSet(XPointerReference pointer) =>
        Lookup<StructuredDataDefSetAsset>(pointer, XAssetType.StructuredDataDef);

    public MaterialTechniqueSetAsset DB_AddXAsset(MaterialTechniqueSetAsset techniqueSet, ProviderRegistrationOccurrence providerRegistration) =>
        Root(techniqueSet, XAssetType.Techset, MaterialTechniqueSetAsset.SerializedSize, providerRegistration);
    public MaterialTechniqueSetAsset? ResolveTechniqueSet(XPointerReference pointer) =>
        Lookup<MaterialTechniqueSetAsset>(pointer, XAssetType.Techset);

    public TracerDefAsset DB_AddXAsset(TracerDefAsset tracer, ProviderRegistrationOccurrence providerRegistration) =>
        Root(tracer, XAssetType.Tracer, TracerDefAsset.SerializedSize, providerRegistration, "TracerDef");
    public TracerDefAsset? ResolveTracerDef(XPointerReference pointer) => Lookup<TracerDefAsset>(pointer, XAssetType.Tracer);

    // Serialized ColMapSp and ColMapMp both canonicalize as ColMapMp after marking the staged root in use.
    public ClipMapAsset DB_AddXAsset(XAssetType serializedType, ClipMapAsset clipMap,
        ProviderRegistrationOccurrence providerRegistration)
    {
        if (serializedType != XAssetType.ColMapMp && serializedType != XAssetType.ColMapSp)
            throw new ArgumentOutOfRangeException(nameof(serializedType), serializedType,
                "The ClipMap DB_AddXAsset wrapper only accepts ColMapSp or ColMapMp.");
        var spec = XAssetTypeRuntimeMetadataCatalog.Get(serializedType);
        if (spec.NativePoolCopySize != ClipMapAsset.SerializedSize || spec.SerializedRootSize != ClipMapAsset.SerializedSize ||
            spec.CanonicalType != XAssetType.ColMapMp)
            throw new InvalidOperationException($"{serializedType} runtime metadata does not describe the required 0x100-byte ColMapMp pool copy.");
        Blocks.WriteInt32(Staging(clipMap, "ColMap").Add(4), 1);
        clipMap.MarkInUseForRegistration();
        return DB_AddXAsset<ClipMapAsset>(serializedType, clipMap.Name, clipMap, providerRegistration);
    }

    public MaterialAsset? ResolveMaterial(XPointerReference pointer) => Lookup(pointer, XAssetType.Material, materials);

    public MaterialAsset DB_AddXAsset(MaterialAsset material, ProviderRegistrationOccurrence providerRegistration)
    {
        var entry = Store(material, XAssetType.Material, MaterialAsset.SerializedSize,
            providerRegistration, out bool added);
        var selected = (MaterialAsset)entry.Asset;
        if (added && ReferenceEquals(material, selected) && !entry.IsReferencePlaceholder)
            MaterialTechniqueStateCacheCore.ApplyNewProvider(material, AssetLoadSessionCore.AssetPool, entry);
        return materials[providerRegistration.SourcePointerCell] = selected;
    }

    public WeaponAsset? ResolveWeapon(XPointerReference pointer) => Lookup<WeaponAsset>(pointer, XAssetType.Weapon);

    // WeaponVariantDef has a 0x74-byte serialized body and a 0x684-byte native pool copy from the
    // TEMP scratch window.
    public WeaponAsset DB_AddXAsset(WeaponAsset weapon, ProviderRegistrationOccurrence providerRegistration)
    {
        var address = Staging(weapon, "Weapon");
        var root = Blocks.ReadBytes(address, WeaponAsset.SerializedSize);
        if (address.BlockType != XFileBlockType.TEMP)
            throw new InvalidDataException($"Weapon staging address {address} is not in the TEMP block.");
        var memory = Blocks.ZoneMemory ?? throw new InvalidOperationException("Cannot snapshot a Weapon pool copy before DB_InitStreams.");
        var temp = memory[XFileBlockType.TEMP].Data;
        if (address.Offset < 0 || address.Offset > temp.Length)
            throw new InvalidDataException($"Weapon staging address {address} lies outside TEMP.");

        // The native weapon copy includes TEMP scratch bytes past the serialized root.
        var window = new byte[WeaponAsset.NativePoolCopySize];
        int length = Math.Min(temp.Length - address.Offset, window.Length);
        temp.AsSpan(address.Offset, length).CopyTo(window);
        const XAssetType type = XAssetType.Weapon;
        return (WeaponAsset)RegisterAsset(type, type, weapon.Name, weapon, address, root, providerRegistration,
            out _, Blocks, window, length).Asset;
    }

    public MenuDefAsset? ResolveMenuDef(XPointerReference pointer) => Lookup<MenuDefAsset>(pointer, XAssetType.Menu);

    public MenuDefAsset DB_AddXAsset(MenuDefAsset menu, ProviderRegistrationOccurrence providerRegistration)
    {
        var entry = Store(menu, XAssetType.Menu, MenuDefAsset.SerializedSize,
            providerRegistration, out _, "MenuDef");
        var selected = (MenuDefAsset)entry.Asset;
        if (menu.ItemCount <= 0) return selected;
        var root = menu.StagingAddress ?? throw new InvalidDataException("MenuDef has no staging address for ItemDef owner patching.");
        var label = $"MenuDef {menu.Window.Name ?? "<unnamed>"}";
        var raw = Blocks.ReadInt32(root.Add(0x128));
        if (!XPointerCodec.TryDecodeBlockAddress(raw, out var table))
            throw new InvalidDataException($"{label} has {menu.ItemCount} item(s), but its materialized +0x128 table pointer is 0x{unchecked((uint)raw):X8}.");
        Blocks.ValidateMaterializedRange(table, checked(menu.ItemCount * 4), label + " ItemDef table", raw);
        for (int i = 0; i < menu.ItemCount; ++i)
        {
            var itemLabel = $"{label} ItemDef[{i}]";
            int pointer = Blocks.ReadInt32(table.Add(checked(4 * i)));
            if (!XPointerCodec.TryDecodeBlockAddress(pointer, out var item))
                throw new InvalidDataException($"{itemLabel} has invalid materialized pointer 0x{unchecked((uint)pointer):X8}.");
            Blocks.ValidateMaterializedRange(item, ItemDefAsset.SerializedSize, itemLabel, pointer);
            Blocks.WriteInt32(item.Add(0x134), entry.Address.RawValue);
            if (i < menu.Items.Count) menu.Items[i].Item?.SetRuntimeParentAddress(entry.Address);
        }
        return selected;
    }

    public XModelAsset DB_AddXAsset(XModelAsset model, ProviderRegistrationOccurrence providerRegistration)
    {
        var entry = Store(model, XAssetType.XModel, XModelAsset.SerializedSize, providerRegistration, out _);
        var result = (XModelAsset)entry.Asset;
        var levels = result.NumLods;
        if (levels > 4 || levels > result.Lods.Count)
            throw new InvalidDataException($"Canonical XModel '{result.Name}' declares {levels} LODs but exposes {result.Lods.Count}; maximum is 4.");

        ushort total = 0;
        for (int i = 0; i < levels; i++)
        {
            var lod = result.Lods[i];
            var surfaces = lod.ModelSurfs ?? throw new InvalidDataException(
                $"Canonical XModel '{result.Name}' LOD {i} has no canonical XModelSurfs object.");
            if (!TryGetCanonicalXModelSurfsEntry(surfaces, out var pool) ||
                pool.AssetType != XAssetType.XModelSurfs || pool.HeaderBytes.Length != XModelSurfsAsset.SerializedSize)
                throw new InvalidDataException($"Canonical XModel '{result.Name}' LOD {i} does not reference a complete type-3 XModelSurfs header.");

            ReadOnlySpan<byte> header = pool.HeaderBytes;
            var pointer = ReadInt32BigEndian(header[4..]);
            var count = ReadUInt16BigEndian(header[8..]);
            var masks = new uint[6];
            for (int j = 0; j < masks.Length; ++j)
                masks[j] = ReadUInt32BigEndian(header[(12 + 4 * j)..]);
            var start = total;
            total = checked((ushort)(count + start));
            lod.ApplyCanonicalSurfaceFixup(count, start, masks,
                new XPointer<byte[]>(pointer, XPointerResolutionMode.Direct, lod.SurfsRuntimePointer.CellAddress));

            var patch = entry.HeaderBytes.AsSpan(0x40 + i * XModelLodInfo.SerializedSize);
            WriteUInt16BigEndian(patch[4..], count);
            WriteUInt16BigEndian(patch[6..], start);
            header.Slice(12, 24).CopyTo(patch[12..]);
            WriteInt32BigEndian(patch[36..], pointer);
            if (!ReferenceEquals(entry.HeaderBytes, entry.NativePoolCopyBytes))
            {
                var native = entry.NativePoolCopyBytes.AsSpan(0x40 + i * XModelLodInfo.SerializedSize);
                patch.Slice(4, 4).CopyTo(native[4..]);
                patch.Slice(12, 28).CopyTo(native[12..]);
            }
        }
        if (total > byte.MaxValue)
            throw new InvalidDataException($"Canonical XModel '{result.Name}' has {total} LOD surfaces; XModel +0x06 is one byte.");
        result.ApplyCanonicalSurfaceCount((byte)total);
        entry.NativePoolCopyBytes[6] = entry.HeaderBytes[6] = (byte)total;
        return result;
    }
}
