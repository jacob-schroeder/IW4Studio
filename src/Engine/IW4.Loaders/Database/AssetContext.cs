using IW4.Game.Assets;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Assets.XModel;
using IW4.Game.Database.Streaming;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Loaders.Pointers;
using IW4.Runtime.Assets;
using IW4.Runtime.Database;
using IW4.Runtime.Diagnostics;
using IW4.Runtime.Strings;

namespace IW4.Loaders.Database;

// Loader-owned state for PS3 asset readers. This managed context is not an original engine structure.
public partial class DbLoadExecutionContext
{
    readonly TypedMaterializationRegistry registry = new();
    readonly Dictionary<XBlockAddress, MaterialAsset> materials = [];
    readonly Dictionary<XBlockAddress, object> menuNodes = [];
    readonly Dictionary<XBlockAddress, CPlane> planes = [];
    readonly Dictionary<XBlockAddress, MaterialTechniqueAsset> techniques = [];
    readonly Dictionary<XBlockAddress, MaterialVertexDeclarationAsset> declarations = [];
    readonly Dictionary<XBlockAddress, IReadOnlyList<uint>> states = [];

    public DbLoadExecutionContext(XAssetLoadSession assetLoadSession,
        MaterialTechniqueStateCache? materialTechniqueStateCache = null)
    {
        ArgumentNullException.ThrowIfNull(assetLoadSession);
        AssetLoadSessionCore = assetLoadSession;
        MaterialTechniqueStateCacheCore = materialTechniqueStateCache ?? new();
        PointerReader = new(Blocks, assetLoadSession.AssetPool);
    }

    public DbStreamState Blocks { get; } = new();
    public XFilePointerReader PointerReader { get; }
    public LoadDiagnostics Diagnostics { get; } = new();
    public ZoneScriptStringTable ZoneScriptStrings => AssetLoadSessionCore.ZoneScriptStrings;
    protected XAssetLoadSession AssetLoadSessionCore { get; }
    protected MaterialTechniqueStateCache MaterialTechniqueStateCacheCore { get; }

    internal void ReleaseMaterializations()
    {
        registry.Clear();
        Release(menuNodes);
        Release(materials);
        Release(planes);
        Release(techniques);
        Release(declarations);
        Release(states);

        static void Release<T>(Dictionary<XBlockAddress, T> entries)
        {
            entries.Clear();
            entries.TrimExcess();
        }
    }

    internal T RegisterMaterialized<T>(XBlockAddress address, T value, string targetName) where T : class =>
        registry.Register(address, value, targetName);

    internal bool TryGetMaterialized<T>(XBlockAddress address, out T? value) where T : class =>
        registry.TryGet(address, out value);

    internal T ResolveMaterializedDirect<T>(XPointerReference pointer, string targetName) where T : class =>
        registry.ResolveDirectOffset<T>(pointer, targetName);

    internal T RegisterMaterializedView<T>(XBlockAddress address, string serializedView, T value, string targetName)
        where T : class => registry.RegisterView(address, serializedView, value, targetName);

    internal bool TryGetMaterializedView<T>(XBlockAddress address, string serializedView, out T? value)
        where T : class => registry.TryGetView(address, serializedView, out value);

    public bool TryGetMenuObject<T>(XBlockAddress address, out T? value) where T : class
    {
        value = menuNodes.GetValueOrDefault(address) as T;
        return value != null;
    }

    // Recursive menus can refer to an earlier block object. Keep its managed node at the materialized address.
    public void RegisterMenuObject<T>(XBlockAddress address, T value) where T : class
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!menuNodes.TryAdd(address, value) && !ReferenceEquals(menuNodes[address], value))
            throw new InvalidDataException($"Menu graph address {address} was materialized as both {menuNodes[address].GetType().Name} and {typeof(T).Name}.");
    }

    public bool TryGetClipPlane(XBlockAddress address, out CPlane? value) => planes.TryGetValue(address, out value);

    // A packed CPlane may refer to an earlier LARGE geometry record rather than an asset-pool alias.
    public void RegisterClipPlane(XBlockAddress address, CPlane value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!planes.TryAdd(address, value) && !ReferenceEquals(planes[address], value))
            throw new InvalidDataException($"ColMap CPlane address {address} was materialized more than once.");
    }

    // TEMP bytes can be rewound, so the stable alias cell owns the loadBits snapshot.
    internal IReadOnlyList<uint> RegisterGfxStateLoadBits(XBlockAddress aliasCell, IReadOnlyList<uint> loadBits)
    {
        ArgumentNullException.ThrowIfNull(loadBits);
        if (loadBits.Count != 2)
            throw new InvalidDataException($"GfxStateBits loadBits at {aliasCell} contains {loadBits.Count} words; expected exactly 2.");
        if (!states.TryGetValue(aliasCell, out var prior))
            return states[aliasCell] = Array.AsReadOnly(new[] { loadBits[0], loadBits[1] });
        if (prior[0] == loadBits[0] && prior[1] == loadBits[1]) return prior;
        throw new InvalidDataException($"GfxStateBits alias cell {aliasCell} was registered with conflicting loadBits 0x{prior[0]:X8}/0x{prior[1]:X8} and 0x{loadBits[0]:X8}/0x{loadBits[1]:X8}.");
    }

    internal IReadOnlyList<uint> ResolveGfxStateLoadBits(XPointerReference pointer)
    {
        if (pointer.Type == PointerType.Offset && pointer.ResolutionMode == XPointerResolutionMode.AliasCell &&
            pointer.PackedAddress is { } key)
            return states.GetValueOrDefault(key) ??
                throw new InvalidDataException($"GfxStateBits loadBits alias cell {key} has no immutable payload snapshot.");
        throw new InvalidDataException($"GfxStateBits loadBits pointer 0x{unchecked((uint)pointer.Raw):X8} is not a packed alias-cell pointer.");
    }

    static T KeepLarge<T>(Dictionary<XBlockAddress, T> owners, XBlockAddress at, T value, string kind,
        string parameter, string conflict, Func<T, T, bool> same) where T : class
    {
        ArgumentNullException.ThrowIfNull(value, parameter);
        if (at.BlockType != XFileBlockType.LARGE)
            throw new InvalidDataException($"{kind} semantic owner {at} is not in the LARGE stream.");
        if (owners.TryAdd(at, value)) return value;
        var existing = owners[at];
        if (same(existing, value)) return existing;
        throw new InvalidDataException($"{kind} {at} was registered with conflicting {conflict}.");
    }

    static T GetLarge<T>(Dictionary<XBlockAddress, T> owners, XPointerReference source, string kind) where T : class
    {
        if (source.Type == PointerType.Offset && source.ResolutionMode == XPointerResolutionMode.Direct &&
            source.PackedAddress is { } key)
            return owners.GetValueOrDefault(key) ??
                throw new InvalidDataException($"Packed {kind} target {key} has no earlier materialized semantic owner.");
        throw new InvalidDataException($"{kind} pointer 0x{unchecked((uint)source.Raw):X8} is not a packed direct pointer.");
    }

    internal MaterialVertexDeclarationAsset RegisterMaterialVertexDeclaration(XBlockAddress address,
        MaterialVertexDeclarationAsset declaration) =>
        KeepLarge(declarations, address, declaration, "MaterialVertexDeclaration", nameof(declaration), "layouts",
            static (left, right) => left.StreamCount == right.StreamCount && left.HasOptionalSourceRaw == right.HasOptionalSourceRaw &&
                left.Routing.SequenceEqual(right.Routing));

    internal MaterialVertexDeclarationAsset ResolveMaterialVertexDeclaration(XPointerReference pointer) =>
        GetLarge(declarations, pointer, "MaterialVertexDeclaration");

    internal MaterialTechniqueAsset RegisterMaterialTechnique(XBlockAddress address, MaterialTechniqueAsset technique) =>
        KeepLarge(techniques, address, technique, "MaterialTechnique", nameof(technique), "roots",
            static (left, right) => left.Flags == right.Flags && left.PassCount == right.PassCount && left.Name == right.Name);

    internal MaterialTechniqueAsset ResolveMaterialTechnique(XPointerReference pointer) =>
        GetLarge(techniques, pointer, "MaterialTechnique");

    internal bool TryGetCanonicalXModelSurfsEntry(XModelSurfsAsset asset, out XAssetPoolEntry entry) =>
        AssetLoadSessionCore.AssetPool.TryGetEntry(asset, out entry);

    internal void PatchCanonicalAssetPointerCell(XPointerReference pointer, BaseAsset canonical,
        string missingCellMessage, string missingRuntimeMessage)
    {
        ArgumentNullException.ThrowIfNull(canonical);
        Blocks.WriteInt32(pointer.CellAddress ?? throw new InvalidDataException(missingCellMessage),
            canonical.RuntimeAddress?.RawValue ?? throw new InvalidDataException(missingRuntimeMessage));
    }

    internal void PatchCanonicalAssetPointerCellIfPresent(XPointerReference pointer, BaseAsset canonical,
        string missingRuntimeMessage)
    {
        ArgumentNullException.ThrowIfNull(canonical);
        if (pointer.CellAddress != null)
            PatchCanonicalAssetPointerCell(pointer, canonical, string.Empty, missingRuntimeMessage);
    }

    // Capture the source occurrence and reserve its durable insert cell before nested TEMP scopes
    // can reuse the address.
    public ProviderRegistrationOccurrence BeginProviderRegistration(XPointerReference pointer)
    {
        bool insert = pointer.Type == PointerType.Insert;
        if (!insert && pointer.Type != PointerType.Inline)
            throw new InvalidDataException($"XAsset provider source 0x{unchecked((uint)pointer.Raw):X8} is not an inline or insert pointer.");
        var source = pointer.CellAddress ?? throw new InvalidDataException("An XAsset provider source has no serialized pointer cell.");
        XBlockAddress? extra = insert ? Blocks.AllocateInsertPointerCell() : null;
        return Blocks.CaptureBridge?.CreateProviderRegistrationOccurrence(source, extra) ?? new(source, 0, extra);
    }

    protected void PatchProviderReference(ProviderRegistrationOccurrence providerRegistration, int canonicalRaw)
    {
        var (cell, _, extra) = providerRegistration;
        Blocks.WriteInt32(cell, canonicalRaw);
        if (extra is { } copy) Blocks.WriteInt32(copy, canonicalRaw);
    }

    public static string NormalizeLoadedAssetName(string serializedName)
    {
        ArgumentNullException.ThrowIfNull(serializedName);
        var value = serializedName.Trim();
        return value.StartsWith(',') ? string.Concat(",", value.AsSpan(1).Trim()) : value;
    }

    protected virtual void OnAssetProviderRegistered(ProviderRegistrationOccurrence providerRegistration,
        XAssetProviderMaterialization provider, XAssetProviderId activeProviderId) { }

    protected XAssetPoolEntry RegisterAsset(XAssetType serializedType, XAssetType canonicalFamily, string? originalName,
        BaseAsset asset, XBlockAddress stagingAddress, ReadOnlySpan<byte> headerBytes,
        ProviderRegistrationOccurrence providerRegistration, out bool added, DbStreamState? sourceBlocks = null,
        ReadOnlySpan<byte> nativePoolCopyBytes = default, int? nativePoolCopyCapturedLength = null)
    {
        ArgumentNullException.ThrowIfNull(asset);
        var name = NormalizeLoadedAssetName(originalName ?? "");
        var result = AssetLoadSessionCore.RegisterAsset(canonicalFamily, name, asset, stagingAddress, headerBytes,
            out added, out XAssetProviderId id, sourceBlocks, nativePoolCopyBytes, nativePoolCopyCapturedLength);

        if (!AssetLoadSessionCore.AssetPool.TryGetSlot(result.Address, out XAssetSlot? slot) || slot is null)
            throw new InvalidDataException($"DB_AddXAsset registered {canonicalFamily} '{name}', but its canonical slot cannot be recovered for provenance capture.");
        var incoming = slot.Providers.SingleOrDefault(provider => provider.Id == id) ??
            throw new InvalidDataException($"DB_AddXAsset registered provider {id}, but the canonical slot does not contain it.");
        var disposition = incoming.IsReferencePlaceholder ? XAssetProviderRegistrationDisposition.ReferencePlaceholder :
            XAssetProviderRegistrationDisposition.FullDefinition;
        var identity = new XAssetStableIdentity(serializedType, canonicalFamily, name);
        OnAssetProviderRegistered(providerRegistration,
            new XAssetProviderMaterialization(incoming.Id, identity, name, asset, disposition), slot.ActiveProvider.Id);
        PatchProviderReference(providerRegistration, result.Address.RawValue);
        return result;
    }

    protected T? Lookup<T>(XPointerReference p, XAssetType type, Dictionary<XBlockAddress, T>? map = null)
        where T : BaseAsset
    {
        var pool = AssetLoadSessionCore.AssetPool;
        if (pool.TryResolve(p.Raw, type, out T? hit)) return hit;
        if (map != null && p.PackedAddress is { } at && map.TryGetValue(at, out hit)) return hit;
        if (p.Type != PointerType.Offset || p.ResolutionMode != XPointerResolutionMode.AliasCell ||
            p.PackedAddress is not { } cell) return null;
        int raw = Blocks.ReadInt32(cell);
        if (pool.TryResolve(raw, type, out hit)) return hit;
        return map != null && XPointerCodec.TryDecodeBlockAddress(raw, out var target) ?
            map.GetValueOrDefault(target) : null;
    }

    public TAsset? ResolveCanonicalAsset<TAsset>(XPointerReference pointer, XAssetType serializedType)
        where TAsset : BaseAsset
    {
        var meta = XAssetTypeRuntimeMetadataCatalog.Get(serializedType);
        return meta.HasCanonicalRegistration ? Lookup<TAsset>(pointer, meta.CanonicalType) : null;
    }

    public virtual int SoundFileCount => 1;
    const string ImageError = "This load execution context does not provide the transitional GfxImage registration and DB-header binding capability.";
    public virtual int? AllocateGfxImageStreamIndex(bool hasStreamingData) => throw new NotSupportedException(ImageError);
    public virtual IReadOnlyList<DbHeaderImageStreamEntry> GetGfxImageStreamEntries(int? imageIndex) =>
        throw new NotSupportedException(ImageError);
    public virtual GfxImageAsset DB_AddXAsset(GfxImageAsset image, ProviderRegistrationOccurrence providerRegistration) =>
        throw new NotSupportedException(ImageError);
    public virtual GfxImageAsset? ResolveGfxImage(XPointerReference pointer) => throw new NotSupportedException(ImageError);
}
