using IW4.Game.Assets;
using IW4.Game.Pointers;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;
using IW4.Runtime.Assets;
using static IW4.Runtime.Database.XAssetMaterializationDisposition;

namespace IW4.Runtime.Database;

public sealed record XAssetListSnapshot(int SerializedOffset, int ScriptStringCount,
    XPointer<XPointer<string>[]> ScriptStringsPointer, IReadOnlyList<XScriptStringEntry> ScriptStrings,
    int AssetCount, XPointer<XAsset[]> AssetsPointer, IReadOnlyList<XAssetListEntrySnapshot> Assets);

public sealed record XAssetListEntrySnapshot(int Index, int SerializedOffset, XBlockAddress AssetPointerCellAddress,
    XAssetType Type, XPointer<BaseAsset> AssetPointer, XAssetHeaderKind HeaderKind)
{
    public int RawHeader => AssetPointer.Value;
    public bool IsOpaqueHeader => HeaderKind is XAssetHeaderKind.Opaque;
}

public sealed record XAssetLoadResult(int Index, BaseAsset? Asset, XAssetRowMaterialization Materialization)
{
    public Ps3ZoneMemory PersistentMemory { get; init; }
}

public enum XAssetMaterializationDisposition
{
    FullDefinition, ResolvedReference, UnresolvedReference, OffsetAlias,
    Null, OpaqueNativeNoOp, Unsupported, FailedRolledBack
}

public enum XAssetProviderRegistrationDisposition { FullDefinition, ReferencePlaceholder }

public sealed record XAssetRowMaterialization(XAssetMaterializationDisposition Disposition,
    XAssetProviderMaterialization? RootProvider, XAssetProviderId? ActiveProviderId);

// Keep only the provider identity needed to detach editable content. Pool state owns copied header bytes.
public sealed record XAssetProviderMaterialization
{
    public XAssetProviderId ProviderId { get; }
    public XAssetStableIdentity Identity { get; }
    public string OriginalName { get; }
    public BaseAsset Asset { get; }
    public XAssetProviderRegistrationDisposition Disposition { get; }

    public XAssetProviderMaterialization(XAssetProviderId providerId, XAssetStableIdentity identity,
        string originalName, BaseAsset asset, XAssetProviderRegistrationDisposition disposition)
    {
        if (providerId.IsNone) throw new ArgumentOutOfRangeException(nameof(providerId));
        OriginalName = originalName ?? throw new ArgumentNullException(nameof(originalName));
        Asset = asset ?? throw new ArgumentNullException(nameof(asset));
        (ProviderId, Identity, Disposition) = (providerId, identity, disposition);
    }
}

internal sealed class XAssetRowMaterializationScope
{
    readonly XAssetListEntrySnapshot entry;
    readonly int start;
    XAssetProviderContribution? rootProvider;
    XAssetType rootSerializedType;
    string? rootName;
    XAssetProviderId? active;
    int roots;
    bool registered, closed;

    public bool IsClosed => closed;

    public XAssetRowMaterializationScope(XAssetListEntrySnapshot row, int sourceStartOffset)
    {
        if (sourceStartOffset < 0) throw new ArgumentOutOfRangeException(nameof(sourceStartOffset));
        start = sourceStartOffset;
        entry = row ?? throw new ArgumentNullException(nameof(row));
    }

    void CheckOpen()
    {
        if (closed) throw new InvalidOperationException("The XAsset row materialization scope is already closed.");
    }

    public void RecordRegistration(XBlockAddress pointerCellAddress, XAssetType serializedType, string name,
        XAssetProviderContribution provider, XAssetProviderId activeProviderId)
    {
        CheckOpen();
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(provider);
        if (provider.Id.IsNone) throw new ArgumentOutOfRangeException(nameof(provider));
        if (activeProviderId.IsNone) throw new ArgumentOutOfRangeException(nameof(activeProviderId));
        registered = true;
        if (pointerCellAddress != entry.AssetPointerCellAddress) return;
        if (++roots == 1)
        {
            rootProvider = provider;
            rootSerializedType = serializedType;
            rootName = name;
            active = activeProviderId;
        }
    }

    public XAssetRowMaterialization Complete(int sourceEndOffset) => Finish(sourceEndOffset, null);

    public void CompleteWithoutResult(int sourceEndOffset)
    {
        Close(sourceEndOffset);
        _ = Classify();
    }

    public XAssetRowMaterialization Discard(int sourceEndOffset, bool unsupported = false) =>
        Finish(sourceEndOffset, unsupported ? Unsupported : FailedRolledBack);

    XAssetRowMaterialization Finish(int sourceEndOffset, XAssetMaterializationDisposition? failure)
    {
        Close(sourceEndOffset);
        return new(failure ?? Classify(), CreateRoot(), active);
    }

    void Close(int sourceEndOffset)
    {
        CheckOpen();
        closed = true;
        if (sourceEndOffset < start) throw new ArgumentOutOfRangeException(nameof(sourceEndOffset));
    }

    XAssetProviderMaterialization? CreateRoot()
    {
        if (rootProvider is not { } provider) return null;
        var disposition = provider.IsReferencePlaceholder ? XAssetProviderRegistrationDisposition.ReferencePlaceholder :
            XAssetProviderRegistrationDisposition.FullDefinition;
        var name = rootName ?? throw new InvalidDataException("Root XAsset registration has no original name.");
        return new(provider.Id, new XAssetStableIdentity(rootSerializedType, provider.AssetType, name),
            name, provider.Asset, disposition);
    }

    XAssetMaterializationDisposition Classify()
    {
        if (entry.IsOpaqueHeader || entry.AssetPointer.Type is PointerType.Offset or PointerType.Null)
        {
            if (registered)
                throw new InvalidDataException($"XAsset row {entry.Index} cannot register providers for its {entry.HeaderKind}/{entry.AssetPointer.Type} disposition.");
            return entry.IsOpaqueHeader ? OpaqueNativeNoOp : entry.AssetPointer.Type is PointerType.Null ? Null : OffsetAlias;
        }

        if (roots != 1)
            throw new InvalidDataException($"XAsset row {entry.Index} {entry.Type} requires exactly one root registration at {entry.AssetPointerCellAddress}, but observed {roots}.");
        if (entry.AssetPointer.Type is not (PointerType.Inline or PointerType.Insert))
            throw new InvalidDataException($"XAsset row {entry.Index} has unsupported pointer disposition {entry.AssetPointer.Type}.");
        if (rootProvider is null || !active.HasValue)
            throw new InvalidDataException("Inline XAsset materialization has no root provider.");
        if (rootProvider.IsReferencePlaceholder)
            return rootProvider.Id == active.Value ? UnresolvedReference : ResolvedReference;
        return FullDefinition;
    }
}
