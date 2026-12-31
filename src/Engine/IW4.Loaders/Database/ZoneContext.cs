using IW4.Game.Assets;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Sound;
using IW4.Game.Database;
using IW4.Game.Database.Streaming;
using IW4.Game.Pointers;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;
using IW4.Runtime.Assets;
using IW4.Runtime.Assets.Lifecycle;
using IW4.Runtime.Database;
using IW4.Runtime.Diagnostics;
using IW4.Runtime.Strings;

namespace IW4.Loaders.Database;

public sealed class DbLoadContext : DbLoadExecutionContext, IDbZoneLoadRuntimeContext
{
    readonly Dictionary<XBlockAddress, GfxImageAsset> images = [];
    XAssetRowMaterializationScope? currentRow;
    int nextImage;

    public DbLoadContext(XAssetPool? assetPool = null, ScriptStringTable? scriptStrings = null,
        MaterialTechniqueStateCache? materialTechniqueStateCache = null,
        IGfxImageRuntimeRegistrationHooks? gfxImageRuntimeRegistrationHooks = null,
        ManagedXAssetRuntimeLifecycle? assetRuntimeLifecycle = null)
        : this(assetRuntimeLifecycle ?? new ManagedXAssetRuntimeLifecycle(), assetPool, scriptStrings,
            materialTechniqueStateCache, gfxImageRuntimeRegistrationHooks) { }

    private DbLoadContext(ManagedXAssetRuntimeLifecycle lifecycle, XAssetPool? pool, ScriptStringTable? strings,
        MaterialTechniqueStateCache? cache, IGfxImageRuntimeRegistrationHooks? hooks)
        : base(new XAssetLoadSession(pool ?? new XAssetPool(), strings ?? new ScriptStringTable(), lifecycle), cache)
    {
        AssetRuntimeLifecycle = lifecycle;
        GfxImageRuntimeRegistrationHooks = hooks;
    }

    public uint SelectedLanguageMask { get; set; }
    public DbHeader? Header { get; set; }
    public ReadOnlyMemory<byte>? DecodedZoneBytes { get; internal set; }
    internal Dictionary<int, (int Offset, int Length, byte[] Digest)> PackedFrames { get; } = [];
    internal bool CaptureZoneObject { get; set; } = true;
    internal bool RetainAssetRows { get; set; } = true;
    internal ZoneObjectCaptureBridge? ZoneObjectCapture { get; private set; }
    public string CurrentFastFileSourceName { get; set; } = "<current fastfile>";

    public XAssetLoadSession AssetLoadSession => AssetLoadSessionCore;
    public XAssetPool AssetPool => AssetLoadSessionCore.AssetPool;
    public ScriptStringTable ScriptStrings => AssetLoadSessionCore.ScriptStrings;
    public MaterialTechniqueStateCache MaterialTechniqueStateCache => MaterialTechniqueStateCacheCore;
    public IGfxImageRuntimeRegistrationHooks? GfxImageRuntimeRegistrationHooks { get; }
    public ManagedXAssetRuntimeLifecycle AssetRuntimeLifecycle { get; }
    public Action<XAssetLoadProgress>? AssetProgress { get; set; }
    public IReadOnlyDictionary<XBlockAddress, GfxImageAsset> GfxImagesByAddress => images;
    public DbZoneHandle ZoneOwner => AssetLoadSessionCore.ZoneOwner;
    IXZoneRuntimeMemory IDbZoneLoadRuntimeContext.Blocks => Blocks;

    public ScriptStringTableEntry InternZoneString(string text, ScriptStringUser user = ScriptStringUser.XZone) =>
        AssetLoadSessionCore.InternZoneString(text, user);
    internal DbZoneContributions FreezeZoneContributions() => AssetLoadSessionCore.FreezeZoneContributions();
    internal void BindZoneOwner(DbZoneHandle zone) => AssetLoadSessionCore.BindZoneOwner(zone);
    internal void BeginZoneObjectCapture(ReadOnlyMemory<byte> decodedTape, XFile layout)
    {
        if (ZoneObjectCapture != null)
            throw new InvalidOperationException("This load context already owns a zone-object capture.");
        Blocks.CaptureBridge = ZoneObjectCapture = new(decodedTape, layout);
    }

    internal ZoneObjectObservation FreezeZoneObjectObservation()
    {
        var capture = ZoneObjectCapture ?? throw new InvalidOperationException("Zone object capture was not initialized.");
        var observation = capture.Freeze();
        Blocks.CaptureBridge = ZoneObjectCapture = null;
        return observation;
    }

    internal XAssetRowMaterializationScope BeginAssetRowMaterialization(XAssetListEntrySnapshot row, int sourceStartOffset)
    {
        if (currentRow != null)
            throw new InvalidOperationException("Nested top-level XAsset materialization scopes are not supported.");
        return currentRow = new(row, sourceStartOffset);
    }

    internal void EndAssetRowMaterialization(XAssetRowMaterializationScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (!ReferenceEquals(scope, currentRow))
            throw new InvalidOperationException("The completed XAsset materialization scope does not belong to this load context.");
        currentRow = null;
    }

    protected override void OnAssetProviderRegistered(ProviderRegistrationOccurrence providerRegistration,
        XAssetType serializedType, string name, XAssetProviderContribution provider, XAssetProviderId activeProviderId)
    {
        currentRow?.RecordRegistration(providerRegistration.SourcePointerCell, serializedType, name, provider, activeProviderId);
        if (ZoneObjectCapture is not { } trace) return;
        var address = provider.Asset.StagingAddress ?? throw new InvalidDataException(
            "Provider registration cannot be captured because its incoming asset has no staging materialization.");
        trace.RecordProvider(providerRegistration, address, provider.Id.Value, activeProviderId.Value, provider.Asset);
    }

    public override int SoundFileCount => Math.Max(checked((int)(Header?.LanguageCount ?? 1)), 1);
    public override int? AllocateGfxImageStreamIndex(bool hasStreamingData) => hasStreamingData ? nextImage++ : null;

    public override IReadOnlyList<DbHeaderImageStreamEntry> GetGfxImageStreamEntries(int? imageIndex)
    {
        if (imageIndex is not int i) return [];
        var header = Header ?? throw new InvalidDataException("Cannot bind GfxImage stream entries before the DB header is loaded.");
        var entries = header.ImageStreamEntries;
        int partCount = GfxImageStreamData.EntryCount;
        int start = checked(i * partCount);
        int stop = checked(start + partCount);
        if (stop > entries.Length)
            throw new InvalidDataException($"GfxImage stream index 0x{i:X} requires DB header entries 0x{start:X}..0x{stop - 1:X}, but the table contains 0x{entries.Length:X} entries.");
        return entries.Slice(start, partCount);
    }

    public void RegisterGfxImage(GfxImageAsset? image, XBlockAddress? pointerCellAddress)
    {
        if (image == null) return;
        if (image.StagingAddress is { } location) images.TryAdd(location, image);
        if (pointerCellAddress is { } cell) images[cell] = image;
    }

    public override GfxImageAsset? ResolveGfxImage(XPointerReference pointer) => Lookup(pointer, XAssetType.Image, images);

    public override GfxImageAsset DB_AddXAsset(GfxImageAsset image, ProviderRegistrationOccurrence providerRegistration)
    {
        var origin = Staging(image, "GfxImage");
        Span<byte> bytes = stackalloc byte[GfxImageAsset.SerializedSize];
        Blocks.ReadSpan(origin, bytes.Length).CopyTo(bytes);
        var hooks = GfxImageRuntimeRegistrationHooks;
        var frames = GfxImageRegistrationPolicy.IsPictureFrames(image);
        GfxImageRegistrationPolicy.ApplyIncomingNullPayloadHeader(image, bytes, hooks);
        const XAssetType type = XAssetType.Image;
        var pooled = RegisterAsset(type, type, image.Name, image, origin, bytes, providerRegistration, out _, Blocks);
        var target = (GfxImageAsset)pooled.Asset;
        if (frames) target = GfxImageRegistrationPolicy.ResolvePictureFramesRedirect(image, hooks) ?? target;
        PatchProviderReference(providerRegistration, target.RuntimeAddress?.RawValue ??
            throw new InvalidDataException($"GfxImage caller target '{target.Name}' has no runtime address."));
        RegisterGfxImage(image, null);
        RegisterGfxImage(target, providerRegistration.SourcePointerCell);
        return target;
    }
}
