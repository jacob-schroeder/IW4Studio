using IW4.Game.Assets;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.XModel;
using IW4.Game.Zone;
using IW4.Linker.Contracts;

namespace IW4.Studio.Documents;

public sealed partial class FastFileEditingSession
{
    /// <summary>Imports a Blender model and its native dependencies as fastfile assets in one revision.</summary>
    public WorkspaceAssetCatalogEntry ImportGlbModel(XModelAssemblyCompileResult compiled) =>
        ImportGlbModel(compiled, null);

    internal WorkspaceAssetCatalogEntry ImportGlbModel(
        XModelAssemblyCompileResult compiled, TargetZoneRowIdentity? emptyModel)
    {
        ArgumentNullException.ThrowIfNull(compiled);
        if (!compiled.IsSuccess)
            throw new InvalidDataException(string.Join(Environment.NewLine, compiled.Issues
                .Where(issue => issue.Severity == AssetValidationSeverity.Error).Select(issue => issue.Message)));
        if (!compiled.IsNewGlbModel)
            throw new ArgumentException("A model compiled from a standalone GLB is required.", nameof(compiled));

        WorkspaceAssetCatalogEntry modelRow;
        lock (_gate)
        {
            ThrowIfDisposedCore();
            XModelAsset model = compiled.Definition;
            AssetKey modelKey = AssetKey.FromDefinition(model);
            DraftState? destination = emptyModel is { } id ? RequireDraft(id) : null;
            if (destination is not null &&
                (destination.CreateCurrentDefinition() is not XModelAsset { NumBones: 0, NumLods: 0, NumSurfs: 0 } blank ||
                 AssetKey.FromDefinition(blank) != modelKey))
                throw new InvalidOperationException("The selected XModel has changed. Import into a new or empty XModel.");

            var live = _revision.LinkRequest.Assets.Providers
                .Where(provider => !provider.IsReferencePlaceholder)
                .GroupBy(provider => provider.Key)
                .ToDictionary(group => group.Key, group => group.Count());
            var ownedRoots = _revision.LinkRequest.Roots
                .Where(root => root.Intent == LinkRootIntent.Owned && root.Asset.HasValue)
                .Select(root => root.Asset!.Value).ToHashSet();
            var existingImageRows = Document.Rows
                .Where(row => row.AssetType == XAssetType.Image &&
                              row.Origin == WorkspaceAssetOrigin.TargetOwnedDefinition)
                .ToLookup(row => row.NormalizedName, StringComparer.Ordinal);
            var dependencyImageRows = Workspace.AssetCatalog.DependencyEntries
                .Where(row => row.AssetType == XAssetType.Image && row.ProviderZone?.IsTarget != true)
                .ToLookup(row => row.NormalizedName, StringComparer.Ordinal);
            // Reuse an image only when the current asset still contains the same
            // native pixels and flags. A user-edited image may retain its generated name.
            var incoming = compiled.Providers.ToDictionary(AssetKey.FromDefinition);
            foreach (var (key, provider) in incoming.ToArray())
            {
                if (provider is GfxImageAsset image)
                {
                    if (live.TryGetValue(key, out int matches))
                    {
                        WorkspaceAssetCatalogEntry[] rows = existingImageRows[key.NormalizedName].ToArray();
                        if (matches != 1 || rows.Length != 1 ||
                            CurrentDefinitionForEntry(rows[0]) is not GfxImageAsset existing ||
                            !XModelAssemblyCompiler.SameImageContent(existing, image))
                            throw new InvalidDataException($"Generated image '{image.Name}' collides with different or unavailable image content.");
                        incoming.Remove(key);
                    }
                    else if (ownedRoots.Contains(key))
                        throw new InvalidDataException($"Generated image '{image.Name}' collides with an existing image root without content.");
                    else if (dependencyImageRows[key.NormalizedName].Any(row =>
                                 row.Definition is not GfxImageAsset dependency ||
                                 !XModelAssemblyCompiler.SameImageContent(dependency, image)))
                        throw new InvalidDataException($"Generated image '{image.Name}' collides with different or unavailable dependency image content.");
                }
                else if (ownedRoots.Contains(key) || IsStockRenderProgram(provider) && live.ContainsKey(key))
                    incoming.Remove(key);
            }
            List<BaseAsset> added = ReferencedAuxiliaryKeys(model, incoming).Select(key => incoming[key]).ToList();
            if (destination is null)
                added.Add(model);

            var adapters = AssetAuthoringAdapterRegistry.CreateDefault();
            foreach (BaseAsset asset in added.Where(asset => !IsStockRenderProgram(asset)))
            {
                string? error = ValidateNewAssetName(asset.SerializedAssetType, asset.SerializedAssetName,
                    allowDependencyOverride: asset is GfxImageAsset);
                if (error is not null)
                    throw new InvalidDataException(error);
            }
            var definitions = destination is null ? added : added.Append(model);
            var sources = definitions.Select(asset => new LinkAssetProviderSource(asset).AsAuthoredDetached()).ToArray();
            AssetKey[] keys = sources.Select(source => AssetKey.FromDefinition(source.Definition)).ToArray();
            LinkAssetPool authored = _authoredAssets.WithoutProviders(keys).WithHighestPrecedenceProviders(sources);
            LinkRoot[] roots = [.. _revision.LinkRequest.Roots, .. added.Select(asset => new LinkRoot(
                $"authored:{Guid.NewGuid():N}", asset.SerializedAssetType, LinkRootIntent.Owned,
                AssetKey.FromDefinition(asset), asset.SerializedAssetName, opaqueHeader: null))];
            // Dependencies may be appended after an existing empty model's stable editor row.
            Publish(authored, roots, publishedProviderKeys: keys, validateRootOrder: true);
            IReadOnlyList<WorkspaceAssetCatalogEntry> entries = Document.AppendDefinitions(added);
            foreach (WorkspaceAssetCatalogEntry entry in entries)
            {
                TargetZoneRowIdentity identity = entry.TargetRowIdentity!.Value;
                _drafts.Add(identity, new DraftState(entry, adapters.AdapterForNewDefinition(entry.Definition!)));
                _addedRows.Add(identity, _revision.Revision);
            }
            if (destination is null)
                modelRow = entries[^1];
            else
            {
                destination.SetCurrent(new XModelDraft(model), _revision.Revision);
                modelRow = destination.Entry;
            }
            RebuildChangeSet();
        }
        NotifyTargetRowsChanged();
        AppliedAssetsChanged?.Invoke(this, EventArgs.Empty);
        return modelRow;
    }

    private static bool IsStockRenderProgram(BaseAsset provider) => provider.SerializedAssetType is
        XAssetType.Techset or XAssetType.VertexShader or XAssetType.PixelShader;

}
