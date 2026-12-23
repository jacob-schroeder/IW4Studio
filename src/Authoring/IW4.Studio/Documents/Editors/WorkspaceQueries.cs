using IW4.Formats.D3dbsp;
using IW4.Formats.XModel;
using IW4.Game.Assets;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Assets.XModel;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Unlinker.D3dbsp;

namespace IW4.Studio.Documents;

public sealed partial class AssetEditorSession
{
    public bool TryResolveWorkspaceDefinition<T>(string? name, out T? definition) where T : BaseAsset
    {
        definition = null;
        if (string.IsNullOrWhiteSpace(name)) return false;
        foreach (var item in Workspace.AssetCatalog.Entries)
        {
            if (item.Definition is not T found || (item.OriginalName != name && item.NormalizedName != name)) continue;
            if (definition is not null)
            {
                definition = null;
                return false;
            }
            definition = found;
        }
        return definition is not null;
    }

    public bool TryResolveTracerMaterial(string? name, out MaterialAsset? material)
    {
        ThrowIfClosed();
        return _session.TryResolveTracerMaterial(name, out material);
    }

    public bool TryResolveWorkspaceMaterial(string? name, out MaterialAsset? material)
    {
        material = null;
        if (string.IsNullOrWhiteSpace(name)) return false;
        var pool = Workspace.LoadedZone.Context.AssetPool;
        var stamp = pool.Revision;
        if (!pool.TryResolve(XAssetType.Material, name, out MaterialAsset? asset) || !IsActive(asset, stamp)) return false;
        material = asset;
        return true;
    }

    public bool TryResolveWorkspaceTechniqueSet(string? name, out MaterialTechniqueSetAsset? techniqueSet)
    {
        techniqueSet = null;
        if (string.IsNullOrWhiteSpace(name)) return false;
        var pool = Workspace.LoadedZone.Context.AssetPool;
        var stamp = pool.Revision;
        if (!pool.TryResolve(XAssetType.Techset, name, out MaterialTechniqueSetAsset? asset) || !IsActive(asset, stamp)) return false;
        techniqueSet = asset;
        return true;
    }

    private bool IsActive(BaseAsset? asset, long revision)
    {
        var pool = Workspace.LoadedZone.Context.AssetPool;
        return asset?.RuntimeAddress?.AssetPoolAddress is { } address &&
            pool.TryGetSlot(address, out var slot) && slot != null &&
            !slot.ActiveProvider.IsReferencePlaceholder && revision == pool.Revision;
    }

    // All loaded XModels using this material must agree on InvHighMipRadius.
    public bool TryResolveWorkspaceXModelMaterialUsage(string? name, out MaterialAsset? material, out ushort invHighMipRadius)
    {
        material = null;
        invHighMipRadius = 0;
        if (string.IsNullOrWhiteSpace(name) || ResolveWorkspaceXModelMaterialUsages(name) is not [var match])
            return false;
        (material, invHighMipRadius) = (match.Material, match.InvHighMipRadius);
        return true;
    }

    public IReadOnlyList<XModelMaterialMapping> ResolveWorkspaceXModelMaterialUsages() =>
        Array.AsReadOnly(ResolveWorkspaceXModelMaterialUsages(null));

    private XModelMaterialMapping[] ResolveWorkspaceXModelMaterialUsages(string? requestedName)
    {
        var start = Workspace.LoadedZone.Context.AssetPool.Revision;
        var radii = new Dictionary<string, ushort?>(StringComparer.Ordinal);
        foreach (var entry in Workspace.AssetCatalog.Entries)
        {
            if (entry.Definition is not XModelAsset model) continue;
            int i = 0;
            foreach (var material in model.Materials)
            {
                if (i >= model.InvHighMipRadius.Count) break;
                ushort radius = model.InvHighMipRadius[i++];
                string? key = material?.Info.Name;
                if (string.IsNullOrWhiteSpace(key) || requestedName != null && requestedName != key) continue;
                if (!radii.TryAdd(key, radius) && radii[key] != radius) radii[key] = null;
            }
        }
        List<XModelMaterialMapping> found = new(radii.Count);
        foreach (var (key, radius) in radii)
            if (radius.HasValue && TryResolveWorkspaceMaterial(key, out var current))
                found.Add(new(current!, radius.Value));
        return start == Workspace.LoadedZone.Context.AssetPool.Revision ? [..found] : [];
    }

    public IReadOnlyList<BaseAsset> CaptureAppliedXModelProviders()
    {
        ThrowIfClosed();
        return RowIdentity is { } row && _adapter.AssetType == XAssetType.XModel ?
            _session.CaptureAppliedXModelProviders(row) : [];
    }

    public IReadOnlyList<BaseAsset> CaptureAppliedWeaponProviders()
    {
        ThrowIfClosed();
        return RowIdentity is { } row && _adapter.AssetType == XAssetType.Weapon ?
            _session.CaptureAppliedWeaponProviders(row) : [];
    }

    private string RequireD3dbspGroupName()
    {
        var raw = Entry.OriginalName;
        var name = Definition?.SerializedAssetName;
        if (!D3dbspAssetTypeFacts.IsOwnedD3dbspGroupName(name))
            name = raw is { Length: > 1 } && raw.StartsWith(',') ? raw[1..] : raw;
        if (D3dbspAssetTypeFacts.IsMultiplayerType(_adapter.AssetType) &&
            D3dbspAssetTypeFacts.IsD3dbspName(raw) && D3dbspAssetTypeFacts.IsOwnedD3dbspGroupName(name)) return name!;
        throw new InvalidOperationException("This editor does not represent a usable D3DBSP asset group.");
    }

    public D3dbspWorkspaceAssetGroup CaptureD3dbspGroup()
    {
        ThrowIfClosed();
        string name = RequireD3dbspGroupName();
        return CanEdit ? _session.CaptureD3dbspGroup(name) : CaptureRuntimeD3dbspGroup(name);
    }

    private D3dbspWorkspaceAssetGroup CaptureRuntimeD3dbspGroup(string assetName)
    {
        var name = assetName;
        _session.ThrowIfDisposed();
        var pool = Workspace.LoadedZone.Context.AssetPool;
        var start = pool.Revision;
        List<BaseAsset> group = [];
        foreach (var type in D3dbspAssetTypeFacts.MultiplayerTypes)
        {
            if (!pool.TryResolve(type, name, out BaseAsset? part) || part is null)
                throw new InvalidDataException($"The runtime asset pool has no current {type} for D3DBSP group '{name}'.");
            group.Add(part);
        }
        if (start != pool.Revision)
            throw new InvalidOperationException("The runtime asset pool changed while the D3DBSP group was being captured.");
        return new(start, name, group);
    }

    public D3dbspFile CreateD3dbspFile() => D3dbspUnlinker.Unlink(CaptureD3dbspGroup().Assets);
    public Task<D3dbspWorkspaceImportResult> ImportD3dbspAsync(string inputPath, bool forceFullbright,
        int fragmentProgramUploadCapacity, CancellationToken cancellationToken)
    {
        CheckWritable();
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        return _session.ImportD3dbspAsync(inputPath, RequireD3dbspGroupName(), forceFullbright,
            fragmentProgramUploadCapacity, cancellationToken);
    }
}
