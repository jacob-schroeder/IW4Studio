using IW4.Game.Assets;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Linker.Contracts;

namespace IW4.Linker.Plans;

internal readonly record struct AssetDependency(AssetKey Key, XAssetType SerializedType,
    string FieldPath, string? ExternalSerializedName = null);

internal abstract class AssetLinkPlan
{
    internal abstract LinkStorageSymbol Root { get; }
    public string OriginalSerializedName { get; }
    protected LinkStorageSymbol NameStorage { get; }
    public bool IsReferencePlaceholder => OriginalSerializedName.StartsWith(',');

    protected AssetLinkPlan(AssetKey key, string originalSerializedName, LinkStorageSymbol nameStorage,
        bool requireReferencePlaceholder = false)
    {
        var name = originalSerializedName;
        if (name == null || name == "" && !AssetKey.AllowsEmptyWireName(key.Family))
            throw new InvalidDataException("Asset name cannot be null or empty.");
        if (name.IndexOf('\0') >= 0) throw new InvalidDataException("Asset name cannot contain NUL.");
        if (name.AsSpan().ContainsAnyExceptInRange((char)0, (char)255))
            throw new InvalidDataException("Asset name must be representable as Latin-1.");
        if (key != AssetKey.FromWireName(key.Family, name))
            throw new InvalidDataException($"Asset name '{name}' does not normalize to {key}.");
        OriginalSerializedName = name;
        if (!IsReferencePlaceholder && requireReferencePlaceholder)
            throw new InvalidDataException($"{key.Family} providers are currently supported only as comma-prefixed references.");
        ArgumentNullException.ThrowIfNull(nameStorage);
        NameStorage = nameStorage;
    }

    protected XStringLinkOperation NameOperation(LinkStorageSymbol owner, int pointerOffset)
        => XStringOperation(owner, pointerOffset, NameStorage, "Asset.Name");

    protected static ProviderLinkOperation ProviderOperation(LinkStorageSymbol owner, int pointerOffset,
        AssetDependency dependency) => new(new(owner, pointerOffset), dependency);

    protected static XStringLinkOperation XStringOperation(LinkStorageSymbol owner, int pointerOffset,
        LinkStorageSymbol value, string fieldPath)
        => new(new(owner, pointerOffset), LinkStorageView.Whole(value), true, fieldPath);

    protected static PresenceStorageLinkOperation PresenceOperation(LinkStorageSymbol owner, int pointerOffset,
        LinkStorageSymbol value, string fieldPath)
        => new(new(owner, pointerOffset), LinkStorageView.Whole(value), fieldPath);

    protected static DirectStorageLinkOperation DirectOperation(LinkStorageSymbol owner, int pointerOffset,
        LinkStorageSymbol target, string fieldPath)
        => new(new(owner, pointerOffset), LinkStorageView.Whole(target), true, fieldPath);

    protected static DirectStorageLinkOperation DirectOperation(LinkStorageSymbol owner, int pointerOffset,
        LinkStorageTarget target, string fieldPath)
        => new(new(owner, pointerOffset), target.View, target.CanMaterializeRoot, fieldPath);

    private static AssetKey ParseName(XAssetType type, string name, string field, string kind)
    {
        try { return AssetKey.FromWireName(CanonicalAssetFamily.FromSerializedType(type), name); }
        catch (ArgumentException e)
        {
            throw new InvalidDataException($"{field} has invalid {kind} name '{name}'.", e);
        }
    }

    protected static IEnumerable<LinkOperation> IndirectXStringOperations(LinkStorageSymbol owner,
        int pointerOffset, LinkStorageSymbol? textStorage, string? assetName, XAssetType serializedType,
        string fieldPath)
    {
        if (textStorage != null)
            yield return XStringOperation(owner, pointerOffset, textStorage, fieldPath);
        if (assetName is { Length: > 0 })
            yield return new DependencyOnlyLinkOperation(
                new(ParseName(serializedType, assetName, fieldPath, "indirect asset"), serializedType, fieldPath));
    }

    private static AssetKey Identify(BaseAsset asset, XAssetType type, string path)
    {
        XAssetType actual;
        try { actual = asset.SerializedAssetType; }
        catch (InvalidOperationException e) { throw new InvalidDataException($"{path} has an invalid provider type.", e); }
        if (actual != type) throw new InvalidDataException($"{path} resolves {actual}, expected {type}.");
        try { return AssetKey.FromDefinition(asset); }
        catch (ArgumentException e) { throw new InvalidDataException($"{path} has an invalid provider identity.", e); }
    }

    protected static AssetDependency? FreezeProviderDependency(XPointerReference retainedPointer,
        BaseAsset? definition, XAssetType expectedType, string fieldPath, string? symbolicName = null,
        bool allowExternalReference = false)
    {
        bool hasPointer = retainedPointer.Type != PointerType.Null;
        if (hasPointer && retainedPointer.ResolutionMode != XPointerResolutionMode.AliasCell)
            throw new InvalidDataException($"{fieldPath} retains a {retainedPointer.ResolutionMode} pointer; provider cells require AliasCell resolution.");

        AssetKey? key = definition == null ? null : Identify(definition, expectedType, fieldPath);
        if (symbolicName != null)
        {
            var named = ParseName(expectedType, symbolicName, fieldPath, "symbolic provider");
            if (key.HasValue && key.Value != named)
                throw new InvalidDataException($"{fieldPath} resolved and symbolic provider identities disagree.");
            key ??= named;
        }
        if (!key.HasValue)
        {
            if (!hasPointer) return null;
            throw new NotSupportedException($"{fieldPath} retains a provider pointer without a semantic provider.");
        }

        if (!allowExternalReference) return new AssetDependency(key.Value, expectedType, fieldPath);
        var name = symbolicName ?? definition?.SerializedAssetName ??
            throw new InvalidDataException($"{fieldPath} permits an external provider but has no serialized name.");
        return new AssetDependency(key.Value, expectedType, fieldPath, name.StartsWith(',') ? name : "," + name);
    }

    public void Emit(LinkEmissionContext context)
    {
        (context ?? throw new ArgumentNullException(nameof(context))).EmitProviderRoot(Root);
    }

    internal void VisitReferences(Action<AssetDependency> visitProviderDependency,
        Action<AssetDependency> visitDependencyOnly, Action<ScriptStringLinkOperation> visitScriptString,
        ISet<LinkStorageSymbol>? visitedStorage = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(visitProviderDependency);
        ArgumentNullException.ThrowIfNull(visitDependencyOnly);
        ArgumentNullException.ThrowIfNull(visitScriptString);
        visitedStorage ??= new HashSet<LinkStorageSymbol>(ReferenceEqualityComparer.Instance);
        Walk(Root);

        void Walk(LinkStorageSymbol node)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!visitedStorage.Add(node)) return;
            foreach (var op in node.Definition.Operations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                switch (op)
                {
                    case ProviderLinkOperation p: visitProviderDependency(p.Dependency); break;
                    case ScriptStringLinkOperation s: visitScriptString(s); break;
                    case DependencyOnlyLinkOperation d: visitDependencyOnly(d.Dependency); break;
                    case MaterializeStorageLinkOperation m: Walk(m.Storage); break;
                    case XStringLinkOperation x: Walk(x.Target.Storage); break;
                    case PresenceStorageLinkOperation u: Walk(u.Target.Storage); break;
                    case DirectStorageLinkOperation direct:
                        Walk(direct.Target.Storage);
                        if (direct.StandaloneValue != null) Walk(direct.StandaloneValue);
                        break;
                    case AliasCellStorageLinkOperation a:
                        Walk(a.AliasCell.Target.Storage);
                        if (a.FirstPublicationMaterialization != null) Walk(a.FirstPublicationMaterialization);
                        break;
                }
            }
        }
    }
}
