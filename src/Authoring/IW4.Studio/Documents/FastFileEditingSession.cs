using System.Numerics;
using IW4.Game.Assets;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.RawFile;
using IW4.Game.Assets.Sound;
using IW4.Game.Assets.StringTable;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Assets.Vehicle;
using IW4.Game.Assets.XModel;
using IW4.Formats.D3dbsp;
using IW4.Game.Database;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Linker.D3dbsp;
using IW4.Linker.Linking;
using IW4.Linker.Packaging;
using IW4.Loaders.Database;
using IW4.Studio.Documents.Memory;

namespace IW4.Studio.Documents;

/// <summary>
/// Exclusively owns one workspace and an immutable, revisioned semantic link
/// state. Mutable schema definitions are accepted only as transient provider
/// sources and are frozen before a revision is published.
/// </summary>
public sealed partial class FastFileEditingSession : IDisposable
{
    // Leave time for an immediate revert, then get ahead of the desktop's memory calculation.
    private static readonly TimeSpan LinkPreparationDelay = TimeSpan.FromMilliseconds(100);
    private readonly object _gate = new();
    private bool _requiresDependencyRootOrder;
    private LinkAssetPool? _targetBaseAssetsValue;
    private LinkAssetPool? _authoredAssetsValue;
    private LinkAssetPool? _detachedEdits;
    private LinkAssetPool _targetBaseAssets
    {
        get
        {
            lock (_gate)
                return _targetBaseAssetsValue ??= Workspace.InitialLinkRequest.Assets;
        }
        set
        {
            lock (_gate)
                _targetBaseAssetsValue = value;
        }
    }
    private LinkAssetPool _authoredAssets
    {
        get
        {
            lock (_gate)
            {
                if (_authoredAssetsValue is null)
                {
                    LinkAssetPool importedIdentities = _targetBaseAssets.ForKeys([]);
                    _authoredAssetsValue = _detachedEdits is null ? importedIdentities
                        : importedIdentities.WithHighestPrecedencePool(_detachedEdits);
                    _detachedEdits = null;
                }
                return _authoredAssetsValue;
            }
        }
        set
        {
            lock (_gate)
                _authoredAssetsValue = value;
        }
    }
    private IReadOnlySet<AssetKey> _maskedTargetBaseProviderKeys =
        new HashSet<AssetKey>();
    private readonly Dictionary<TargetZoneRowIdentity, DraftState> _drafts = [];
    private readonly Dictionary<WorkspaceDependencyAssetIdentity, DraftState> _providerDrafts = [];
    private readonly Dictionary<TargetZoneRowIdentity, long> _addedRows = [];
    private readonly Dictionary<TargetZoneRowIdentity, long> _addedReferenceRows = [];
    private readonly Dictionary<TargetZoneRowIdentity, long> _promotedReferenceRows = [];
    // Each group records every provider it requires; the authored subset lets
    // the last consumer withdraw providers managed by the D3DBSP lifecycle.
    private readonly Dictionary<string, IReadOnlySet<AssetKey>>
        _d3dbspProviderKeys = new(StringComparer.Ordinal);
    private readonly HashSet<AssetKey> _d3dbspAuthoredProviderKeys = [];
    // Generated dependency closures are providers, not document rows. Their
    // ownership is revision workflow state so a later compiled root can
    // withdraw only its own prior auxiliaries.
    private readonly Dictionary<TargetZoneRowIdentity, Dictionary<AssetKey, IW4.Game.Assets.BaseAsset>> _compiledAuxiliaryProviders = [];
    private readonly CancellationTokenSource _cancellation = new();
    private CancellationTokenSource? _linkPreparationDelay;
    private Task? _linkPreparationTask;
    private bool _linkPreparationStarted;
    private AssetChangeSet _changeSet = new([]);
    private DbHeaderAuthoringMetadata _savedHeaderMetadata;
    private uint _savedLanguageMask;
    private IReadOnlyList<string?> _savedScriptStrings;
    private SavedFastFile? _savedFile;
    private Lazy<(ZoneLinkResult Link, ZoneMemoryBreakdown? Memory)>? _preparedLink;
    private FastFileSaveRevision _revision
    {
        get;
        set
        {
            field = value;
            _preparedLink = null;
        }
    }
    private bool _disposed;

    public FastFileEditingSession(FastFileWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        workspace.ThrowIfDisposed();
        Workspace = workspace;
        Document = new TargetZoneDocument(workspace);
        _savedHeaderMetadata = workspace.Document.InitialHeaderMetadata;
        _savedLanguageMask = workspace.InitialLinkRequest.LanguageMask;
        _savedScriptStrings = workspace.InitialLinkRequest.ScriptStrings;
        if (!workspace.IsBlank && !workspace.LoadedZone.SourceSha256.IsEmpty)
            _savedFile = new(workspace.SourcePath, workspace.LoadedZone.SourceSha256, workspace.LoadedZone.Header,
                ZoneMemoryBreakdown.FromLoaded(workspace.LoadedZone, workspace.InitialLinkRequest.Roots), null);
        _revision = new FastFileSaveRevision(
            Revision: 0,
            HeaderMetadata: workspace.Document.InitialHeaderMetadata,
            LinkRequest: workspace.InitialLinkRequest);
        AssetAuthoringAdapterRegistry adapters =
            AssetAuthoringAdapterRegistry.CreateDefault();
        foreach (WorkspaceAssetCatalogEntry entry in Document.Rows)
            AddInitialDraft(entry, adapters);
        foreach (WorkspaceAssetCatalogEntry entry in workspace.AssetCatalog.DependencyEntries)
        {
            if (entry.DependencyIdentity is { } identity &&
                entry.HasTargetProvider)
            {
                _providerDrafts.Add(identity, new DraftState(
                    entry, adapters.RequireAdapter(entry.AssetType)));
            }
        }
        workspace.ClaimEditingSession(this);
    }

    public FastFileWorkspace Workspace { get; }
    public TargetZoneDocument Document { get; }

    public CancellationToken CancellationToken => _cancellation.Token;

    public event EventHandler? TargetRowsChanged;

    /// <summary>Raised after a detached authored definition is published.</summary>
    public event EventHandler? AppliedAssetsChanged;

    internal void NotifyTargetRowsChanged() => TargetRowsChanged?.Invoke(this, EventArgs.Empty);

    internal WorkspaceAssetCatalogEntry AddAsset(
        IW4.Game.Assets.BaseAsset definition,
        IAssetAuthoringAdapter adapter,
        IReadOnlyList<BaseAsset>? generatedProviders = null,
        bool allowDependencyOverride = false)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(adapter);
        if (adapter.AssetType != definition.SerializedAssetType)
        {
            throw new ArgumentException(
                $"The supplied adapter handles {adapter.AssetType}, not " +
                $"{definition.SerializedAssetType}.",
                nameof(adapter));
        }

        IW4.Game.Assets.BaseAsset detachedDefinition = adapter.CreateDefinition(
            adapter.CloneDraft(adapter.CreateDraft(definition)));
        if (detachedDefinition.SerializedAssetType != definition.SerializedAssetType)
        {
            throw new InvalidDataException(
                "The authoring adapter changed the new asset's serialized type.");
        }

        WorkspaceAssetCatalogEntry entry;
        lock (_gate)
        {
            ThrowIfDisposedCore();
            string? nameError = ValidateNewAssetName(
                detachedDefinition.SerializedAssetType,
                detachedDefinition.SerializedAssetName, allowDependencyOverride);
            if (nameError is not null)
                throw new ArgumentException(nameError, nameof(definition));
            IW4.Linker.Contracts.AssetKey key = IW4.Linker.Contracts.AssetKey.FromDefinition(detachedDefinition);
            var auxiliary = (generatedProviders ?? []).ToDictionary(AssetKey.FromDefinition);
            foreach (BaseAsset provider in auxiliary.Values)
            {
                string? error = ValidateNewAssetName(
                    provider.SerializedAssetType, provider.SerializedAssetName, allowDependencyOverride);
                if (error is not null)
                    throw new InvalidDataException(error);
            }
            BaseAsset[] definitions = [detachedDefinition, .. auxiliary.Values];
            AssetKey[] keys = definitions.Select(AssetKey.FromDefinition).ToArray();
            LinkRoot[] roots = [.. _revision.LinkRequest.Roots, new LinkRoot(
                $"authored:{Guid.NewGuid():N}",
                detachedDefinition.SerializedAssetType,
                LinkRootIntent.Owned,
                key,
                detachedDefinition.SerializedAssetName,
                opaqueHeader: null)];
            LinkAssetPool authoredAssets = _authoredAssets
                .WithoutProviders(keys)
                .WithHighestPrecedenceProviders(definitions.Select(asset =>
                    new LinkAssetProviderSource(asset).AsAuthoredDetached()));
            Publish(authoredAssets, roots, publishedProviderKeys: keys);
            entry = Document.AppendDefinition(detachedDefinition);
            _drafts.Add(entry.TargetRowIdentity!.Value, new DraftState(entry, adapter));
            _addedRows.Add(entry.TargetRowIdentity.Value, _revision.Revision);
            // MenuEditingCoordinator owns the lifetime of MenuFile's inline providers.
            if (auxiliary.Count != 0 && detachedDefinition.SerializedAssetType != XAssetType.MenuFile)
                _compiledAuxiliaryProviders.Add(entry.TargetRowIdentity.Value, auxiliary);
            RebuildChangeSet();
        }
        NotifyTargetRowsChanged();
        AppliedAssetsChanged?.Invoke(this, EventArgs.Empty);
        return entry;
    }

    /// <summary>
    /// Imports files recursively as RawFiles using root-relative names, excluding
    /// hidden/system entries and symbolic links.
    /// Existing workspace assets are skipped. File reads and name validation
    /// complete before the batch is published as one revision.
    /// </summary>
    public async Task<(int ImportedCount, int SkippedCount)> ImportRawFileFolderAsync(
        string folderPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        string root = Path.GetFullPath(folderPath);
        CancellationToken cancellationToken = CancellationToken;
        RawFileAsset[] files = await Task.Run(() =>
        {
            var definitions = new List<RawFileAsset>();
            var names = new HashSet<AssetKey>();
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = false,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System |
                    FileAttributes.ReparsePoint
            };
            foreach (string path in Directory.EnumerateFiles(root, "*", options)
                         .OrderBy(path => path, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string name = Path.GetRelativePath(root, path).Replace('\\', '/');
                var draft = new RawFileDraft(new RawFileAsset { Name = name });
                draft.ReplaceCanonicalContent(File.ReadAllBytes(path));
                RawFileAsset definition = draft.ToAsset();
                if (!names.Add(AssetKey.FromDefinition(definition)))
                {
                    throw new InvalidDataException(
                        $"Multiple files map to the RawFile asset name '{name}'.");
                }
                definitions.Add(definition);
            }
            return definitions.ToArray();
        }, cancellationToken);

        int importedCount;
        lock (_gate)
        {
            ThrowIfDisposedCore();
            cancellationToken.ThrowIfCancellationRequested();
            HashSet<string> existingNames = Document.Rows
                .Concat(Workspace.AssetCatalog.DependencyEntries)
                .Where(entry => entry.AssetType == XAssetType.RawFile)
                .Select(entry => entry.NormalizedName)
                .OfType<string>()
                .Concat(_revision.LinkRequest.Assets.Providers
                    .Where(provider => provider.Key.Family.Type == XAssetType.RawFile)
                    .Select(provider => provider.Key.NormalizedName))
                .ToHashSet(StringComparer.Ordinal);
            RawFileAsset[] definitions = files
                .Where(definition => !existingNames.Contains(
                    AssetKey.FromDefinition(definition).NormalizedName))
                .ToArray();
            if (definitions.Length == 0)
                return (0, files.Length);

            foreach (RawFileAsset definition in definitions)
            {
                string? error = ValidateNewAssetName(XAssetType.RawFile, definition.Name);
                if (error is not null)
                    throw new InvalidDataException($"RawFile '{definition.Name}': {error}");
            }
            IAssetAuthoringAdapter adapter = RequireHostedAdapter(definitions[0]);
            AssetKey[] keys = definitions.Select(AssetKey.FromDefinition).ToArray();
            LinkAssetPool authoredAssets = _authoredAssets
                .WithHighestPrecedenceProviders(definitions.Select(definition =>
                    new LinkAssetProviderSource(definition).AsAuthoredDetached()));
            LinkRoot[] roots =
            [
                .. _revision.LinkRequest.Roots,
                .. definitions.Select(definition => new LinkRoot(
                    $"authored:{Guid.NewGuid():N}",
                    XAssetType.RawFile,
                    LinkRootIntent.Owned,
                    AssetKey.FromDefinition(definition),
                    definition.Name,
                    opaqueHeader: null))
            ];
            Publish(authoredAssets, roots, publishedProviderKeys: keys);
            foreach (WorkspaceAssetCatalogEntry entry in Document.AppendDefinitions(definitions))
            {
                TargetZoneRowIdentity identity = entry.TargetRowIdentity!.Value;
                _drafts.Add(identity, new DraftState(entry, adapter));
                _addedRows.Add(identity, _revision.Revision);
            }
            RebuildChangeSet();
            importedCount = definitions.Length;
        }

        NotifyTargetRowsChanged();
        AppliedAssetsChanged?.Invoke(this, EventArgs.Empty);
        return (importedCount, files.Length - importedCount);
    }

    /// <summary>
    /// Publishes all assets compiled from one D3DBSP in one revision. Existing
    /// same-name map rows are replaced in place and missing top-level map rows
    /// are appended; MapEnts remains a nested provider unless the document
    /// already exposes it as a row.
    /// </summary>
    public async Task<D3dbspWorkspaceImportResult> ImportD3dbspAsync(
        string inputPath,
        string assetName,
        bool forceFullbright,
        int fragmentProgramUploadCapacity,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(assetName);
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken, cancellationToken);
        CancellationToken token = operation.Token;
        token.ThrowIfCancellationRequested();
        var (revision, models) = CaptureAvailableD3dbspXModels();
        var request = new D3dbspLinkRequest(inputPath, assetName, forceFullbright,
            fragmentProgramUploadCapacity, models);
        D3dbspLinkResult linked = await Task.Run(() => D3dbspAssetLinker.Link(request, token), token);
        token.ThrowIfCancellationRequested();
        return ImportD3dbsp(linked, revision, token);
    }

    private (long Revision, IReadOnlyList<XModelAsset> Models) CaptureAvailableD3dbspXModels()
    {
        lock (_gate)
        {
            ThrowIfDisposedCore();
            var modelsByKey = new Dictionary<AssetKey, XModelAsset>();
            foreach (WorkspaceAssetCatalogEntry entry in Document.Rows.Where(entry =>
                         entry.AssetType == XAssetType.XModel &&
                         entry.Definition is XModelAsset))
            {
                if (CurrentDefinitionForEntry(entry) is XModelAsset model)
                    modelsByKey.TryAdd(AssetKey.FromDefinition(model), model);
            }

            if (!Workspace.IsBlank)
            {
                foreach (var slot in Workspace.LoadedZone.Context.AssetPool.Slots.Where(slot =>
                             slot.AssetType == XAssetType.XModel &&
                             !slot.ActiveProvider.IsReferencePlaceholder))
                {
                    if (slot.ActiveProvider.Asset is XModelAsset model)
                        modelsByKey.TryAdd(AssetKey.FromDefinition(model), model);
                }
            }

            return (_revision.Revision, Array.AsReadOnly(modelsByKey.Values.ToArray()));
        }
    }

    private D3dbspWorkspaceImportResult ImportD3dbsp(
        D3dbspLinkResult linked, long expectedRevision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(linked);
        Dictionary<XAssetType, BaseAsset> definitionsByType =
            RequireD3dbspDefinitions(linked);
        string assetName = definitionsByType[XAssetType.GfxMap]
            .SerializedAssetName!;
        string normalizedName = AssetKey.FromDefinition(
            definitionsByType[XAssetType.GfxMap]).NormalizedName;
        StringTableAsset generatedConfigStringBaseline =
            D3dbspAssetLinker.CreatePs3DmConfigStringBaseline(
                assetName,
                linked.Checksum);
        AssetKey configStringKey = AssetKey.FromDefinition(
            generatedConfigStringBaseline);

        WorkspaceAssetCatalogEntry[] importedRows;
        int addedRowCount;
        int replacedRowCount;
        long revision;
        lock (_gate)
        {
            ThrowIfDisposedCore();
            cancellationToken.ThrowIfCancellationRequested();
            if (_revision.Revision != expectedRevision)
                throw new InvalidOperationException("The workspace changed while the map was linking. Import the map again.");
            WorkspaceAssetCatalogEntry[] existingRows = Document.Rows
                .Where(entry =>
                    D3dbspAssetTypeFacts.IsMultiplayerType(entry.AssetType) &&
                    string.Equals(
                        entry.NormalizedName,
                        normalizedName,
                        StringComparison.Ordinal))
                .ToArray();
            if (existingRows.Any(entry =>
                    entry.Origin != WorkspaceAssetOrigin.TargetOwnedDefinition ||
                    entry.Access != WorkspaceAssetAccess.Editable ||
                    entry.Definition is null))
            {
                throw new InvalidOperationException(
                    $"The D3DBSP group '{assetName}' collides with a target row that is not an editable owned definition.");
            }
            IGrouping<XAssetType, WorkspaceAssetCatalogEntry>? duplicateRows =
                existingRows.GroupBy(entry => entry.AssetType)
                    .FirstOrDefault(group => group.Count() != 1);
            if (duplicateRows is not null)
            {
                throw new InvalidDataException(
                    $"The D3DBSP group '{assetName}' has multiple {duplicateRows.Key} target rows.");
            }
            WorkspaceAssetCatalogEntry? spellingMismatch = existingRows
                .FirstOrDefault(entry => !string.Equals(
                    entry.OriginalName,
                    assetName,
                    StringComparison.Ordinal));
            if (spellingMismatch is not null)
            {
                throw new InvalidOperationException(
                    $"The existing group uses wire name '{spellingMismatch.OriginalName}'. Import with that exact spelling to replace it.");
            }

            WorkspaceAssetCatalogEntry[] configStringRows = Document.Rows
                .Where(entry =>
                    entry.AssetType == XAssetType.StringTable &&
                    string.Equals(
                        entry.NormalizedName,
                        configStringKey.NormalizedName,
                        StringComparison.Ordinal))
                .ToArray();
            if (configStringRows.Length > 1)
            {
                throw new InvalidDataException(
                    $"The D3DBSP group '{assetName}' has multiple PS3 deathmatch configstring baseline rows.");
            }
            WorkspaceAssetCatalogEntry? configStringRow =
                configStringRows.SingleOrDefault();
            if (configStringRow is not null &&
                (configStringRow.Origin != WorkspaceAssetOrigin.TargetOwnedDefinition ||
                 configStringRow.Access != WorkspaceAssetAccess.Editable ||
                 configStringRow.Definition is null))
            {
                throw new InvalidOperationException(
                    $"The PS3 deathmatch configstring baseline for '{assetName}' collides with a target row that is not an editable owned definition.");
            }

            Dictionary<XAssetType, WorkspaceAssetCatalogEntry> existingByType =
                existingRows.ToDictionary(entry => entry.AssetType);
            BaseAsset[] addedMapDefinitions = D3dbspAssetTypeFacts.MultiplayerTypes
                .Where(assetType =>
                    assetType != XAssetType.MapEnts &&
                    !existingByType.ContainsKey(assetType))
                .Select(assetType => definitionsByType[assetType])
                .ToArray();
            var pending = new List<(DraftState State, object Candidate)>();
            foreach ((XAssetType assetType, WorkspaceAssetCatalogEntry entry) in
                     existingByType)
            {
                DraftState state = RequireDraft(entry.TargetRowIdentity!.Value);
                pending.Add((
                    state,
                    state.Adapter.CreateDraft(definitionsByType[assetType])));
            }
            StringTableAsset configStringDefinition;
            if (configStringRow is null)
            {
                configStringDefinition = generatedConfigStringBaseline;
            }
            else
            {
                StringTableAsset currentConfigString =
                    CurrentDefinitionForEntry(configStringRow) as StringTableAsset
                    ?? throw new InvalidDataException(
                        $"The configstring row for '{assetName}' is not a StringTable definition.");
                configStringDefinition =
                    D3dbspAssetLinker.RefreshPs3DmConfigStringBaseline(
                        currentConfigString,
                        assetName,
                        linked.Checksum);
                DraftState state = RequireDraft(
                    configStringRow.TargetRowIdentity!.Value);
                pending.Add((
                    state,
                    state.Adapter.CreateDraft(configStringDefinition)));
            }
            BaseAsset[] addedDefinitions = configStringRow is null
                ? [.. addedMapDefinitions, configStringDefinition]
                : addedMapDefinitions;

            IReadOnlySet<AssetKey> priorProviderKeys =
                _d3dbspProviderKeys.TryGetValue(
                    normalizedName,
                    out IReadOnlySet<AssetKey>? prior)
                    ? prior
                    : new HashSet<AssetKey>();
            BaseAsset[] ownedProviders = definitionsByType.Values
                .Concat(linked.NestedAssets.Where(asset =>
                    !D3dbspAssetTypeFacts.IsMultiplayerType(
                        asset.SerializedAssetType)))
                .Append(configStringDefinition)
                .GroupBy(AssetKey.FromDefinition)
                .Select(group => group.First())
                .ToArray();
            AssetKey[] groupProviderKeys = ownedProviders
                .Select(AssetKey.FromDefinition)
                .Concat(linked.DependencyReferences.Select(
                    AssetKey.FromDefinition))
                .Distinct()
                .ToArray();
            HashSet<AssetKey> otherGroupProviderKeys = _d3dbspProviderKeys
                .Where(pair => !string.Equals(
                    pair.Key,
                    normalizedName,
                    StringComparison.Ordinal))
                .SelectMany(pair => pair.Value)
                .ToHashSet();
            AssetKey[] withdrawablePriorKeys = priorProviderKeys
                .Where(key =>
                    _d3dbspAuthoredProviderKeys.Contains(key) &&
                    !groupProviderKeys.Contains(key) &&
                    !otherGroupProviderKeys.Contains(key) &&
                    !IsCompiledProviderOwned(key))
                .ToArray();
            var availableKeys = _revision.LinkRequest.Assets.Providers
                .Select(provider => provider.Key)
                .Where(key => !withdrawablePriorKeys.Contains(key))
                .ToHashSet();
            availableKeys.UnionWith(
                ownedProviders.Select(AssetKey.FromDefinition));
            BaseAsset[] dependencyFallbacks = linked.DependencyReferences
                .Where(asset => availableKeys.Add(AssetKey.FromDefinition(asset)))
                .ToArray();
            BaseAsset[] publishedDefinitions = ownedProviders
                .Concat(dependencyFallbacks)
                .GroupBy(AssetKey.FromDefinition)
                .Select(group => group.First())
                .ToArray();
            AssetKey[] publishedKeys = publishedDefinitions
                .Select(AssetKey.FromDefinition)
                .ToArray();
            AssetKey[] replacedProviderKeys = withdrawablePriorKeys
                .Concat(ownedProviders.Select(AssetKey.FromDefinition))
                .Distinct()
                .ToArray();
            LinkAssetPool authoredAssets = _authoredAssets
                .WithoutProviders(replacedProviderKeys)
                .WithHighestPrecedenceProviders(publishedDefinitions.Select(
                    definition => new LinkAssetProviderSource(definition)
                        .AsAuthoredDetached()));
            LinkRoot[] roots =
            [
                .. _revision.LinkRequest.Roots,
                .. addedDefinitions.Select(definition => new LinkRoot(
                    $"d3dbsp:{Guid.NewGuid():N}:{definition.SerializedAssetType}",
                    definition.SerializedAssetType,
                    LinkRootIntent.Owned,
                    AssetKey.FromDefinition(definition),
                    definition.SerializedAssetName,
                    opaqueHeader: null))
            ];

            cancellationToken.ThrowIfCancellationRequested();
            Publish(
                authoredAssets,
                roots,
                publishedProviderKeys: publishedKeys);
            foreach ((DraftState state, object candidate) in pending)
                state.SetCurrent(candidate, _revision.Revision);

            IReadOnlyList<WorkspaceAssetCatalogEntry> addedEntries =
                Document.AppendDefinitions(addedDefinitions);
            foreach (WorkspaceAssetCatalogEntry entry in addedEntries)
            {
                IAssetAuthoringAdapter adapter = RequireHostedAdapter(
                    entry.Definition!);
                _drafts.Add(
                    entry.TargetRowIdentity!.Value,
                    new DraftState(entry, adapter));
                _addedRows.Add(
                    entry.TargetRowIdentity.Value,
                    _revision.Revision);
            }

            _d3dbspProviderKeys[normalizedName] =
                new HashSet<AssetKey>(groupProviderKeys);
            _d3dbspAuthoredProviderKeys.ExceptWith(withdrawablePriorKeys);
            _d3dbspAuthoredProviderKeys.UnionWith(publishedKeys);
            HashSet<AssetKey> requiredD3dbspProviderKeys = _d3dbspProviderKeys
                .SelectMany(pair => pair.Value)
                .ToHashSet();
            _d3dbspAuthoredProviderKeys.IntersectWith(
                requiredD3dbspProviderKeys);
            RebuildChangeSet();
            importedRows = existingRows
                .Concat(configStringRow is null
                    ? []
                    : [configStringRow])
                .Concat(addedEntries)
                .OrderBy(entry => entry.TargetRowIdentity!.Value.SerializedIndex)
                .ToArray();
            addedRowCount = addedEntries.Count;
            replacedRowCount = existingRows.Length +
                (configStringRow is null ? 0 : 1);
            revision = _revision.Revision;
        }

        if (addedRowCount != 0)
            NotifyTargetRowsChanged();
        AppliedAssetsChanged?.Invoke(this, EventArgs.Empty);
        return new D3dbspWorkspaceImportResult(
            revision,
            assetName,
            importedRows,
            addedRowCount,
            replacedRowCount,
            linked.DiscardedLightByteCount);
    }

    public long Revision
    {
        get
        {
            lock (_gate)
            {
                ThrowIfDisposedCore();
                return _revision.Revision;
            }
        }
    }

    public AssetChangeSet ChangeSet
    {
        get
        {
            lock (_gate)
            {
                ThrowIfDisposedCore();
                return _changeSet;
            }
        }
    }

    public bool IsDirty
    {
        get
        {
            lock (_gate)
            {
                ThrowIfDisposedCore();
                return !_changeSet.IsEmpty ||
                    HasPendingHeaderPropertiesChangeCore() ||
                    HasPendingScriptStringChangeCore();
            }
        }
    }

    public bool HasPendingHeaderPropertiesChange
    {
        get
        {
            lock (_gate)
            {
                ThrowIfDisposedCore();
                return HasPendingHeaderPropertiesChangeCore();
            }
        }
    }

    /// <summary>
    /// Header properties and script-string table each contribute one changed item.
    /// </summary>
    public int PendingDocumentChangeCount
    {
        get
        {
            lock (_gate)
            {
                ThrowIfDisposedCore();
                return (HasPendingHeaderPropertiesChangeCore() ? 1 : 0) +
                    (HasPendingScriptStringChangeCore() ? 1 : 0);
            }
        }
    }

    /// <summary>Measures the applied zone without packaging or writing a fastfile.</summary>
    public ZoneMemoryBreakdown CaptureAppliedZoneMemory(CancellationToken cancellationToken)
    {
        Lazy<(ZoneLinkResult Link, ZoneMemoryBreakdown? Memory)> prepared;
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIfDisposedCore();
            // Header-only changes keep the saved zone's layout, including retail string order.
            if (CanReuseSavedZone() && _savedFile is { } saved)
                return saved.Memory;
            prepared = PrepareLink(new ZoneLinker());
        }

        var (link, memory) = prepared.Value;
        cancellationToken.ThrowIfCancellationRequested();
        return memory ?? throw new InvalidDataException(string.Join(" ", link.Errors));
    }

    internal ZoneLinkResult LinkForSave(FastFileSaveRevision revision, ZoneLinker linker)
    {
        Lazy<(ZoneLinkResult Link, ZoneMemoryBreakdown? Memory)> prepared;
        lock (_gate)
        {
            ThrowIfDisposedCore();
            if (!ReferenceEquals(_revision, revision))
                throw new InvalidOperationException($"Semantic revision {revision.Revision} became stale before linking.");
            prepared = PrepareLink(linker);
        }
        return prepared.Value.Link;
    }

    // Share in-flight work too. Cancelling a UI measurement must not cancel a save of the same revision.
    private Lazy<(ZoneLinkResult Link, ZoneMemoryBreakdown? Memory)> PrepareLink(ZoneLinker linker)
    {
        if (_preparedLink is not null) return _preparedLink;
        var request = CaptureLinkRequestCore(out bool project);
        var token = _cancellation.Token;
        return _preparedLink = new(() => ZoneMemoryBreakdown.LinkAndMeasure(linker, request, project, token));
    }

    /// <summary>Captures the values used by the target assets and any standalone declarations.</summary>
    public ScriptStringEditSnapshot CaptureScriptStrings()
    {
        long revision;
        ZoneLinkRequest request;
        bool project;
        lock (_gate)
        {
            revision = _revision.Revision;
            request = CaptureLinkRequestCore(out project);
        }
        if (project) request = ZoneLinker.ProjectDependencyRootOrder(request);
        return new ScriptStringEditSnapshot(
            this,
            revision,
            new ZoneLinker().InspectScriptStrings(request));
    }

    /// <summary>Applies a complete edited table if its asset graph is still current.</summary>
    public bool ApplyScriptStrings(
        ScriptStringEditSnapshot snapshot,
        IReadOnlyList<string?> values)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(values);
        lock (_gate)
        {
            ThrowIfDisposedCore();
            if (!ReferenceEquals(snapshot.Owner, this))
                throw new ArgumentException("The snapshot belongs to another editing session.", nameof(snapshot));
            if (_revision.Revision != snapshot.Revision)
                throw new InvalidOperationException("The script-string table changed while it was being edited. Reopen the editor and try again.");
            if (values.Count > ushort.MaxValue + 1)
                throw new ArgumentException("Script-string tables cannot exceed the 16-bit zone-local index range.", nameof(values));
            string?[] candidate = values.ToArray();
            var candidateValues = new HashSet<string?>(StringComparer.Ordinal);
            for (int index = 0; index < candidate.Length; index++)
            {
                string? value = candidate[index];
                if (!candidateValues.Add(value))
                    throw new ArgumentException($"Script string {index} duplicates another table value.", nameof(values));
                if (value is null)
                    continue;
                if (value.Contains('\0') || value.Any(character => character > byte.MaxValue))
                {
                    throw new ArgumentException(
                        $"Script string {index} must be Latin-1 text without NUL.",
                        nameof(values));
                }
            }

            if (candidate.Length > ushort.MaxValue && !candidateValues.Contains(null))
                throw new ArgumentException("At most 65,535 distinct non-null script strings can be interned.", nameof(values));
            ZoneLinkRequest previous = _revision.LinkRequest;
            if (candidate.SequenceEqual(snapshot.Rows.Select(row => row.Text), StringComparer.Ordinal))
                return false;

            ZoneScriptStringRow? missing = snapshot.Rows.FirstOrDefault(row =>
                row.AssetUseCount != 0 && !candidateValues.Contains(row.Text));
            if (missing is not null)
            {
                throw new InvalidOperationException(
                    $"Script string '{missing.Text ?? "<null>"}' is required by {missing.AssetUseCount} asset(s).");
            }

            var usedValues = snapshot.Rows
                .Where(row => row.AssetUseCount != 0)
                .Select(row => row.Text)
                .ToHashSet(StringComparer.Ordinal);
            string?[] additions = candidate.Where(value => !usedValues.Contains(value)).ToArray();
            if (additions.SequenceEqual(previous.ScriptStrings, StringComparer.Ordinal))
                return false;
            var request = previous.WithMetadata(
                previous.LanguageMask,
                previous.SelectedLanguageMask,
                additions);
            _revision = new FastFileSaveRevision(
                checked(_revision.Revision + 1),
                _revision.HeaderMetadata,
                request);
            return true;
        }
    }

    /// <summary>Validates one new hosted-definition name against live rows and the imported pool.</summary>
    public string? ValidateNewAssetName(XAssetType assetType, string? name) =>
        ValidateNewAssetName(assetType, name, allowDependencyOverride: false);

    internal string? ValidateNewAssetName(XAssetType assetType, string? name, bool allowDependencyOverride)
    {
        lock (_gate)
        {
            ThrowIfDisposedCore();
            if (!Enum.IsDefined(assetType))
                throw new ArgumentOutOfRangeException(nameof(assetType));
            if (string.IsNullOrWhiteSpace(name))
                return "Name is required.";
            if (!string.Equals(name, name.Trim(), StringComparison.Ordinal))
                return "Name cannot contain leading or trailing whitespace.";
            if (name[0] == ',')
                return "Name cannot begin with a comma because that spelling denotes an external reference.";
            if (name.Any(character => character == '\0' || character > byte.MaxValue))
                return "Name must be a Latin-1 string without embedded null characters.";
            if (name.Replace('\\', '/').Split('/').Any(segment => segment.Length == 0))
                return "Name cannot contain empty path segments.";

            CanonicalAssetFamily family =
                CanonicalAssetFamily.FromSerializedType(assetType);
            string normalized = AssetKey.FromWireName(family, name).NormalizedName;
            bool targetCollision = Document.Rows.Any(entry =>
                CanonicalAssetFamily.FromSerializedType(entry.AssetType) == family &&
                string.Equals(entry.NormalizedName, normalized, StringComparison.Ordinal));
            bool poolCollision = _revision.LinkRequest.Assets.Providers
                .Any(provider => provider.Key.Family == family && string.Equals(
                    provider.Key.NormalizedName,
                    normalized,
                    StringComparison.Ordinal));
            if (targetCollision || poolCollision)
                return $"A {assetType} named '{name}' already exists in the active fastfile.";
            bool dependencyCollision = !allowDependencyOverride && Workspace.AssetCatalog.DependencyEntries
                .Any(entry =>
                    entry.ProviderZone?.IsTarget != true &&
                    CanonicalAssetFamily.FromSerializedType(entry.AssetType) == family &&
                    string.Equals(entry.NormalizedName, normalized, StringComparison.Ordinal));
            return dependencyCollision
                ? $"An asset named '{name}' already exists in the workspace."
                : null;
        }
    }

    public AppliedAssetDefinitionsCapture CaptureAppliedAssets(
        IEnumerable<XAssetType> assetTypes,
        Func<string, bool>? includeName = null)
    {
        HashSet<XAssetType> requested = ValidateCapturedAssetTypes(assetTypes);

        lock (_gate)
        {
            ThrowIfDisposedCore();
            AppliedAssetDefinition[] definitions = Document.Rows
                .Where(entry => entry.TargetRowIdentity is not null &&
                    requested.Contains(entry.AssetType) &&
                    (includeName is null || entry.OriginalName is { } name && includeName(name)) &&
                    _drafts.ContainsKey(entry.TargetRowIdentity.Value))
                .Select(entry =>
                {
                    TargetZoneRowIdentity identity = entry.TargetRowIdentity!.Value;
                    return new AppliedAssetDefinition(
                        identity,
                        DetachPublicAudioAsset(
                            _drafts[identity].CreateCurrentDefinition()));
                })
                .ToArray();
            return new AppliedAssetDefinitionsCapture(_revision.Revision, definitions);
        }
    }

    public AppliedAssetDefinitionsCapture CaptureCurrentTargetAssets(
        IEnumerable<XAssetType> assetTypes)
    {
        HashSet<XAssetType> requested = ValidateCapturedAssetTypes(assetTypes);

        lock (_gate)
        {
            ThrowIfDisposedCore();
            return CaptureTargetDefinitions(requested);
        }
    }

    private AppliedAssetDefinitionsCapture CaptureTargetDefinitions(IReadOnlySet<XAssetType> requested)
    {
        AppliedAssetDefinition[] definitions = Document.Rows
            .Where(entry => entry.TargetRowIdentity is not null &&
                entry.Origin == WorkspaceAssetOrigin.TargetOwnedDefinition &&
                entry.Access == WorkspaceAssetAccess.Editable &&
                requested.Contains(entry.AssetType) &&
                entry.Definition is not null)
            .Select(entry =>
            {
                TargetZoneRowIdentity identity = entry.TargetRowIdentity!.Value;
                return new AppliedAssetDefinition(
                    identity,
                    DetachPublicAudioAsset(
                        CurrentDefinitionForEntry(entry)));
            })
            .ToArray();
        return new AppliedAssetDefinitionsCapture(_revision.Revision, definitions);
    }

    /// <summary>
    /// Captures the synchronized assets represented by one owned D3DBSP wire
    /// name. MapEnts may be supplied by the ClipMap instead of a target row.
    /// </summary>
    public D3dbspWorkspaceAssetGroup CaptureD3dbspGroup(string assetName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetName);
        if (!D3dbspAssetTypeFacts.IsOwnedD3dbspGroupName(assetName))
        {
            throw new ArgumentException(
                "A D3DBSP group requires an owned wire name containing .d3dbsp.",
                nameof(assetName));
        }

        string normalizedName = AssetKey.FromWireName(
            CanonicalAssetFamily.FromSerializedType(XAssetType.GfxMap),
            assetName).NormalizedName;
        lock (_gate)
        {
            ThrowIfDisposedCore();
            var definitions = new List<BaseAsset>();
            foreach (WorkspaceAssetCatalogEntry entry in Document.Rows.Where(entry =>
                         entry.TargetRowIdentity is not null &&
                         D3dbspAssetTypeFacts.IsMultiplayerType(entry.AssetType) &&
                         string.Equals(
                             entry.NormalizedName,
                             normalizedName,
                             StringComparison.Ordinal) &&
                         entry.Definition is not null))
            {
                definitions.Add(CurrentDefinitionForEntry(entry));
            }

            HashSet<XAssetType> capturedTypes = definitions
                .Select(definition => definition.SerializedAssetType)
                .ToHashSet();
            ClipMapAsset[] clipMaps = definitions
                .OfType<ClipMapAsset>()
                .Where(clipMap =>
                    clipMap.SerializedAssetType == XAssetType.ColMapMp)
                .ToArray();
            if (!capturedTypes.Contains(XAssetType.MapEnts) &&
                clipMaps.Length == 1 &&
                clipMaps[0].MapEnts is { } nestedMapEnts)
            {
                definitions.Add(nestedMapEnts);
                capturedTypes.Add(XAssetType.MapEnts);
            }
            definitions.AddRange(Workspace.AssetCatalog.DependencyEntries
                .Where(entry =>
                    D3dbspAssetTypeFacts.IsMultiplayerType(entry.AssetType) &&
                    !capturedTypes.Contains(entry.AssetType) &&
                    string.Equals(
                        entry.NormalizedName,
                        normalizedName,
                        StringComparison.Ordinal) &&
                    entry.Definition is not null)
                .Select(entry => entry.Definition!));

            return new D3dbspWorkspaceAssetGroup(
                _revision.Revision,
                assetName,
                definitions);
        }
    }

    public SourceAssetDumpCapture CaptureSourceAssets(
        IEnumerable<XAssetType> assetTypes)
    {
        HashSet<XAssetType> requested = ValidateCapturedAssetTypes(assetTypes);

        lock (_gate)
        {
            ThrowIfDisposedCore();
            IEnumerable<BaseAsset> resolvedReferences = Document.Rows
                .Where(entry =>
                    entry.Origin == WorkspaceAssetOrigin.TargetResolvedReference &&
                    entry.ContentSource == WorkspaceAssetContentSource.ResolvedProvider &&
                    requested.Contains(entry.AssetType))
                .Select(entry => entry.Definition)
                .OfType<BaseAsset>();
            IEnumerable<BaseAsset> targetProviders = Workspace.AssetCatalog.DependencyEntries
                .Where(entry =>
                    entry.Origin == WorkspaceAssetOrigin.DependencyOnly &&
                    entry.ContentSource == WorkspaceAssetContentSource.ResolvedProvider &&
                    entry.ProviderZone?.IsTarget == true &&
                    requested.Contains(entry.AssetType))
                .Select(entry => entry.DependencyIdentity is { } identity &&
                    _providerDrafts.TryGetValue(identity, out DraftState? state) &&
                    (entry.AssetType == XAssetType.LoadedSound ||
                     !ReferenceEquals(state.TargetProvider, entry.TargetProvider) &&
                     IsCurrentProviderDraft(state))
                        ? entry.AssetType == XAssetType.LoadedSound
                            ? CurrentLoadedSoundForState(state)
                            : state.CreateCurrentDefinition()
                        : entry.Definition)
                .OfType<BaseAsset>();
            BaseAsset[] providers = resolvedReferences.Concat(targetProviders)
                .Select(DetachPublicAudioAsset).ToArray();
            return new SourceAssetDumpCapture(CaptureTargetDefinitions(requested), Array.AsReadOnly(providers),
                Document.Rows.Count(row => requested.Contains(row.AssetType) && !row.HasDefinition),
                Document.Rows.Count(row => !requested.Contains(row.AssetType)));
        }
    }

    private static BaseAsset DetachPublicAudioAsset(BaseAsset definition) =>
        definition switch
        {
            SoundAliasListAsset sound => SoundDraft.CopyDetached(sound),
            LoadedSound loaded => SoundDraft.Copy(loaded),
            _ => definition
        };

    private static Dictionary<XAssetType, BaseAsset> RequireD3dbspDefinitions(
        D3dbspLinkResult linked)
    {
        BaseAsset[] definitions = linked.Roots
            .Concat(linked.NestedAssets)
            .Where(definition => D3dbspAssetTypeFacts.IsMultiplayerType(
                definition.SerializedAssetType))
            .ToArray();
        var byType = new Dictionary<XAssetType, BaseAsset>();
        foreach (XAssetType assetType in D3dbspAssetTypeFacts.MultiplayerTypes)
        {
            BaseAsset[] matches = definitions
                .Where(definition => definition.SerializedAssetType == assetType)
                .ToArray();
            if (matches.Length != 1)
            {
                throw new InvalidDataException(
                    $"A linked D3DBSP must contain exactly one {assetType} definition; found {matches.Length}.");
            }

            byType.Add(assetType, matches[0]);
        }

        string? assetName = byType[XAssetType.GfxMap].SerializedAssetName;
        if (!D3dbspAssetTypeFacts.IsOwnedD3dbspName(assetName))
        {
            throw new InvalidDataException(
                "A linked D3DBSP must use one owned .d3dbsp wire name.");
        }
        BaseAsset? mismatched = byType.Values.FirstOrDefault(definition =>
            !string.Equals(
                definition.SerializedAssetName,
                assetName,
                StringComparison.Ordinal));
        if (mismatched is not null)
        {
            throw new InvalidDataException(
                $"The linked {mismatched.SerializedAssetType} definition does not use the D3DBSP wire name '{assetName}'.");
        }

        return byType;
    }

    private BaseAsset CurrentDefinitionForEntry(
        WorkspaceAssetCatalogEntry entry)
    {
        TargetZoneRowIdentity identity = entry.TargetRowIdentity ??
            throw new InvalidDataException(
                "A current target definition requires a target-row identity.");
        var definition = _drafts.TryGetValue(identity, out DraftState? draft)
            ? draft.CreateCurrentDefinition()
            : entry.Definition ?? throw new InvalidDataException(
                "A current target definition requires semantic content.");
        if (entry.Definition is { } baseline && !ReferenceEquals(baseline, definition) &&
            _packageStreamOwners.TryGetValue(baseline, out var owner))
            _packageStreamOwners.AddOrUpdate(definition, owner);
        return definition;
    }

    internal bool TryResolveTracerMaterial(string? name, out MaterialAsset? material)
    {
        material = null;
        if (string.IsNullOrWhiteSpace(name))
            return false;
        AssetKey key;
        try
        {
            key = AssetKey.FromWireName(
                CanonicalAssetFamily.FromSerializedType(XAssetType.Material), name);
        }
        catch (ArgumentException)
        {
            return false;
        }

        lock (_gate)
        {
            ThrowIfDisposedCore();
            ZoneLinkRequest request = _revision.LinkRequest;
            WorkspaceAssetCatalogEntry? target = Document.Rows.FirstOrDefault(entry =>
                entry.AssetType == XAssetType.Material &&
                entry.Origin == WorkspaceAssetOrigin.TargetOwnedDefinition &&
                entry.NormalizedName == key.NormalizedName && entry.Definition is MaterialAsset);
            if (target is not null)
            {
                material = (MaterialAsset)CurrentDefinitionForEntry(target);
                return true;
            }

            LinkAssetProvider[] providers = request.Assets.Providers
                .Where(provider => provider.Key == key && provider.SerializedType == XAssetType.Material)
                .ToArray();
            string? externalRootName = request.Roots.FirstOrDefault(root =>
                root.Asset == key && root.Intent == LinkRootIntent.External)?.OriginalSerializedName;
            LinkAssetProvider? fullProvider = providers.FirstOrDefault(provider => !provider.IsReferencePlaceholder);
            WorkspaceAssetCatalogEntry? dependency = Workspace.AssetCatalog.DependencyEntries
                .FirstOrDefault(entry => entry.AssetType == XAssetType.Material &&
                    entry.NormalizedName == key.NormalizedName &&
                    (entry.ProviderZone?.IsTarget != true || providers.Length > 0));
            if (externalRootName is null && fullProvider is not null)
            {
                if (dependency is { ProviderZone.IsTarget: true, Definition: MaterialAsset loaded } &&
                    loaded.SerializedAssetName == fullProvider.OriginalSerializedName)
                {
                    material = loaded;
                    return true;
                }

                material = new MaterialAsset { Info = new MaterialInfo { Name = fullProvider.OriginalSerializedName } };
                return true;
            }

            string? wireName = externalRootName ?? providers.FirstOrDefault()?.OriginalSerializedName ??
                dependency?.OriginalName;
            if (wireName is null)
                return false;

            // The Save As pool only includes target providers. Keep catalog-only
            // materials symbolic so the linker can emit their external identity.
            material = new MaterialAsset
            {
                Info = new MaterialInfo { Name = wireName.StartsWith(',') ? wireName : $",{wireName}" }
            };
            return true;
        }
    }

    private static HashSet<XAssetType> ValidateCapturedAssetTypes(
        IEnumerable<XAssetType> assetTypes)
    {
        ArgumentNullException.ThrowIfNull(assetTypes);
        var requested = new HashSet<XAssetType>(assetTypes);
        if (requested.Any(type => !Enum.IsDefined(type)))
            throw new ArgumentOutOfRangeException(nameof(assetTypes));

        return requested;
    }

    /// <summary>The current immutable request snapshot.</summary>
    public ZoneLinkRequest LinkRequest
    {
        get
        {
            lock (_gate)
            {
                ThrowIfDisposedCore();
                return _revision.LinkRequest;
            }
        }
    }

    public DbHeaderAuthoringMetadata HeaderMetadata
    {
        get
        {
            lock (_gate)
            {
                ThrowIfDisposedCore();
                return _revision.HeaderMetadata;
            }
        }
    }

    public uint LanguageMask
    {
        get
        {
            lock (_gate)
            {
                ThrowIfDisposedCore();
                return _revision.LinkRequest.LanguageMask;
            }
        }
    }

    /// <summary>
    /// Publishes header values and the serialized language mask together as
    /// one semantic revision. The loader-only selected-language context is
    /// preserved when possible and otherwise derived from the new mask.
    /// </summary>
    public bool UpdateHeaderProperties(
        DbHeaderAuthoringMetadata headerMetadata,
        uint languageMask)
    {
        ArgumentNullException.ThrowIfNull(headerMetadata);
        lock (_gate)
        {
            ThrowIfDisposedCore();
            // A header draft can predate a save. Only the save transaction owns the timestamp.
            headerMetadata = headerMetadata with
            {
                FileCreationTimeRaw = _revision.HeaderMetadata.FileCreationTimeRaw
            };
            if (!headerMetadata.HasSupportedMagic)
            {
                throw new ArgumentException(
                    $"Studio authoring currently supports only unsigned PS3 IW4 magic '{DbHeader.UnsignedMagic}'.",
                    nameof(headerMetadata));
            }
            if (!headerMetadata.HasSupportedVersion)
            {
                throw new ArgumentException(
                    $"Studio authoring currently supports only PS3 IW4 version 0x{(uint)XFileVersion.ModernWarfare2:X}.",
                    nameof(headerMetadata));
            }

            ZoneLinkRequest previous = _revision.LinkRequest;
            uint selectedLanguageMask =
                DbLanguageMask.IsSingleLanguage(previous.SelectedLanguageMask) &&
                (previous.SelectedLanguageMask & languageMask) != 0
                    ? previous.SelectedLanguageMask
                    : 1u << BitOperations.TrailingZeroCount(languageMask);
            if (_revision.HeaderMetadata == headerMetadata &&
                previous.LanguageMask == languageMask)
            {
                return false;
            }

            var request = previous.WithMetadata(
                languageMask,
                selectedLanguageMask,
                previous.ScriptStrings);
            _revision = new FastFileSaveRevision(
                checked(_revision.Revision + 1),
                headerMetadata,
                request);
            return true;
        }
    }

    private ZoneLinkRequest CaptureLinkRequestCore(out bool projectDependencyRootOrder)
    {
        ThrowIfDisposedCore();
        Workspace.ThrowIfDisposed();
        LinkAssetPool? authored = _authoredAssetsValue ?? _detachedEdits;
        // A registration can reference a later Menu even without a package import
        // in this session. Reorder only the link snapshot to keep editor row IDs stable.
        projectDependencyRootOrder = _requiresDependencyRootOrder ||
            authored?.Providers.Any(provider => provider.SerializedType == XAssetType.MenuFile &&
                !provider.IsReferencePlaceholder) == true;
        if (projectDependencyRootOrder || authored is null)
            return _revision.LinkRequest;
        HashSet<AssetKey> authoredImpactFx = authored.Providers
            .Where(provider => provider.SerializedType == XAssetType.ImpactFx &&
                !provider.IsReferencePlaceholder)
            .Select(provider => provider.Key)
            .ToHashSet();
        if (authoredImpactFx.Count == 0)
            return _revision.LinkRequest;
        return ZoneLinker.ProjectImpactFxRootOrder(_revision.LinkRequest, authoredImpactFx);
    }

    /// <summary>
    /// Publishes a candidate from a hosted editor. Provider publication occurs
    /// before this method commits the detached current draft and change state.
    /// </summary>
    internal bool PublishAppliedDefinition(
        TargetZoneRowIdentity identity,
        IW4.Game.Assets.BaseAsset definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        lock (_gate)
        {
            ThrowIfDisposedCore();
            DraftState state = RequireDraft(identity);
            if (definition.SerializedAssetType != state.Entry.AssetType)
            {
                throw new InvalidDataException(
                    "An editor cannot publish a definition with a different asset type.");
            }

            object candidate = state.Adapter.CreateDraft(definition);
            if (state.SemanticallyEqualsCurrent(candidate))
                return false;
            PublishDefinitionCore(state, candidate);
        }

        AppliedAssetsChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Publishes a synchronized hosted-definition set and every supplied
    /// linker provider in one revision before committing any draft state.
    /// </summary>
    internal bool PublishAppliedDefinitions(
        IEnumerable<(TargetZoneRowIdentity Identity,
            IW4.Game.Assets.BaseAsset Definition,
            IReadOnlyList<IW4.Game.Assets.BaseAsset> Providers)> publications,
        IEnumerable<AssetKey> withdrawnProviderKeys,
        bool raiseAppliedAssetsChanged = true,
        bool restoreTargetProvidersOnWithdrawal = false,
        AssetKey? allowedChangedLoadedSoundProviderKey = null)
    {
        ArgumentNullException.ThrowIfNull(publications);
        ArgumentNullException.ThrowIfNull(withdrawnProviderKeys);
        (TargetZoneRowIdentity Identity,
            IW4.Game.Assets.BaseAsset Definition,
            IReadOnlyList<IW4.Game.Assets.BaseAsset> Providers)[] requested =
            publications.ToArray();
        if (requested.Length == 0)
            throw new ArgumentException("At least one definition is required.", nameof(publications));
        if (requested.Select(publication => publication.Identity).Distinct().Count() !=
            requested.Length)
        {
            throw new InvalidDataException(
                "A synchronized publication cannot contain the same target row twice.");
        }
        AssetKey[] requestedWithdrawnKeys = withdrawnProviderKeys
            .Distinct()
            .ToArray();

        lock (_gate)
        {
            ThrowIfDisposedCore();
            if (requestedWithdrawnKeys.Any(_surfaceGeometryOverlays.ContainsKey) ||
                requested.SelectMany(publication => publication.Providers)
                    .Any(provider => _surfaceGeometryOverlays.ContainsKey(AssetKey.FromDefinition(provider))))
                throw new InvalidOperationException(
                    "Finish or revert the edited XModelSurfs collection before replacing its provider.");
            var expandedModelBases = new List<(TargetZoneRowIdentity Identity, XModelDraft Baseline)>();
            for (int index = 0; index < requested.Length; index++)
            {
                if (requested[index].Definition is not XModelAsset model) continue;
                DraftState owner = RequireDraft(requested[index].Identity);
                XModelAsset expanded = PreserveActiveSurfaceBounds(owner, model, out XModelDraft? baseline);
                if (baseline is null) continue;
                requested[index] = (requested[index].Identity, expanded, requested[index].Providers);
                expandedModelBases.Add((owner.Identity, baseline));
            }
            AssetKey[] withdrawnKeys = requestedWithdrawnKeys
                .Where(key => !IsD3dbspProviderRequired(key))
                .ToArray();
            AssetKey[] transferredD3dbspKeys = requestedWithdrawnKeys
                .Where(IsD3dbspProviderRequired)
                .ToArray();
            var pending = new List<(DraftState State, object Candidate)>();
            foreach ((TargetZoneRowIdentity identity,
                IW4.Game.Assets.BaseAsset definition,
                IReadOnlyList<IW4.Game.Assets.BaseAsset> providerDefinitions) in requested)
            {
                ArgumentNullException.ThrowIfNull(definition);
                ArgumentNullException.ThrowIfNull(providerDefinitions);
                if (providerDefinitions.Any(provider => provider is null))
                {
                    throw new ArgumentException(
                        "Provider definitions cannot contain null.",
                        nameof(publications));
                }

                DraftState state = RequireDraft(identity);
                if (definition.SerializedAssetType != state.Entry.AssetType)
                {
                    throw new InvalidDataException(
                        "An editor cannot publish a definition with a different asset type.");
                }

                object candidate = state.Adapter.CreateDraft(definition);
                AssetKey currentKey = AssetKey.FromDefinition(
                    state.CreateCurrentDefinition());
                AssetKey candidateKey = AssetKey.FromDefinition(
                    state.Adapter.CreateDefinition(candidate));
                if (candidateKey != currentKey)
                {
                    throw new InvalidDataException(
                        "An editor cannot change a hosted asset's stable identity.");
                }

                pending.Add((state, candidate));
            }

            if (withdrawnKeys.Length == 0 && pending.All(value =>
                    value.State.SemanticallyEqualsCurrent(value.Candidate)))
                return false;

            LinkAssetProviderSource[] providers = [
                .. requested.SelectMany(publication => new[]
                    { publication.Definition }.Concat(publication.Providers))
                    .Select(provider => new LinkAssetProviderSource(provider)
                        .AsAuthoredDetached())
                    .GroupBy(provider => AssetKey.FromDefinition(provider.Definition))
                    .Select(group => group.First())
            ];
            AssetKey[] replacedProviderKeys = providers
                .Select(provider => AssetKey.FromDefinition(provider.Definition))
                .Concat(withdrawnKeys)
                .Distinct()
                .ToArray();
            LinkAssetPool authoredAssets = _authoredAssets
                .WithoutProviders(replacedProviderKeys)
                .WithHighestPrecedenceProviders(providers);
            Publish(
                authoredAssets,
                _revision.LinkRequest.Roots,
                withdrawnTargetProviderKeys: restoreTargetProvidersOnWithdrawal
                    ? withdrawnKeys.Where(key => !_targetBaseAssets.Providers.Any(
                        provider => provider.Key == key))
                    : withdrawnKeys,
                publishedProviderKeys: providers
                    .Select(provider => AssetKey.FromDefinition(provider.Definition)),
                allowedChangedLoadedSoundProviderKey: allowedChangedLoadedSoundProviderKey);
            foreach ((DraftState state, object candidate) in pending)
                state.SetCurrent(candidate, _revision.Revision);
            foreach ((TargetZoneRowIdentity identity, XModelDraft baseline) in expandedModelBases)
            {
                _surfaceRootOwnerBases[identity] = baseline;
                _surfaceRootOwnerCurrent[identity] = (XModelDraft)RequireDraft(identity).CloneCurrent();
            }
            foreach (var entry in pending.Where(value =>
                         value.Candidate is XModelDraft &&
                         _surfaceRootOwnerBases.ContainsKey(value.State.Identity) &&
                         expandedModelBases.All(expanded => expanded.Identity != value.State.Identity)))
            {
                DraftState state = entry.State;
                XModelDraft currentModel = (XModelDraft)state.CloneCurrent();
                _surfaceRootOwnerBases[state.Identity] = currentModel;
                _surfaceRootOwnerCurrent[state.Identity] = currentModel;
            }
            _d3dbspAuthoredProviderKeys.UnionWith(transferredD3dbspKeys);
            RebuildChangeSet();
        }

        if (raiseAppliedAssetsChanged)
            AppliedAssetsChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    internal bool PublishCompiledXModel(
        TargetZoneRowIdentity identity,
        IW4.Game.Assets.XModel.XModelAsset definition,
        IReadOnlyList<IW4.Game.Assets.BaseAsset> providers) =>
        PublishCompiledDefinition(identity, definition, providers);

    internal bool TryCaptureEditableSoundPayload(
        TargetZoneRowIdentity identity,
        int aliasIndex,
        int fileIndex,
        out LoadedSound? payload,
        out string reason)
    {
        lock (_gate)
        {
            ThrowIfDisposedCore();
            if (!TryResolveEditableSoundPayloadCore(
                    identity,
                    aliasIndex,
                    fileIndex,
                    out _,
                    out LoadedSound? current,
                    out _,
                    out _,
                    out reason))
            {
                payload = null;
                return false;
            }

            payload = SoundDraft.Copy(current!);
            return true;
        }
    }

    internal bool ApplyCompiledSound(
        TargetZoneRowIdentity identity,
        int aliasIndex,
        int fileIndex,
        LoadedSound expectedCurrent,
        LoadedSound replacement,
        out IReadOnlyList<AssetValidationIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(expectedCurrent);
        ArgumentNullException.ThrowIfNull(replacement);
        bool changed;
        AssetValidationIssue[] validation;
        lock (_gate)
        {
            ThrowIfDisposedCore();
            string fieldPath =
                $"sound.aliases[{aliasIndex}].soundFiles[{fileIndex}]";
            if (!TryResolveEditableSoundPayloadCore(
                    identity,
                    aliasIndex,
                    fileIndex,
                    out SoundAliasListAsset? current,
                    out LoadedSound? selected,
                    out AssetKey loadedSoundKey,
                    out bool referencedByAnotherTargetSound,
                    out string reason))
            {
                validation = [new AssetValidationIssue(
                    fieldPath,
                    reason,
                    AssetValidationSeverity.Error)];
                issues = Array.AsReadOnly(validation);
                return false;
            }

            if (!SoundDraft.LoadedSoundEquals(selected, expectedCurrent))
            {
                validation = [new AssetValidationIssue(
                    fieldPath,
                    "The LoadedSound changed after this import was prepared. Import the current payload again.",
                    AssetValidationSeverity.Error)];
                issues = Array.AsReadOnly(validation);
                return false;
            }

            var found = new List<AssetValidationIssue>();
            AssetKey replacementKey = default;
            try
            {
                replacementKey = AssetKey.FromDefinition(replacement);
                if (replacement.Name?.StartsWith(",", StringComparison.Ordinal) == true)
                {
                    found.Add(new AssetValidationIssue(
                        $"{fieldPath}.loadedSound.name",
                        "An imported payload must remain a full LoadedSound definition, not a reference placeholder.",
                        AssetValidationSeverity.Error));
                }
                if (replacementKey != loadedSoundKey)
                {
                    found.Add(new AssetValidationIssue(
                        $"{fieldPath}.loadedSound.name",
                        "An imported payload cannot change the referenced LoadedSound identity.",
                        AssetValidationSeverity.Error));
                }
            }
            catch (ArgumentException exception)
            {
                found.Add(new AssetValidationIssue(
                    $"{fieldPath}.loadedSound.name",
                    exception.Message,
                    AssetValidationSeverity.Error));
            }

            if (replacement.PhysicalData is null)
            {
                found.Add(new AssetValidationIssue(
                    $"{fieldPath}.loadedSound.physicalData",
                    "An imported LoadedSound requires materialized MPEG payload bytes.",
                    AssetValidationSeverity.Error));
            }
            else if (replacement.PhysicalDataByteCount !=
                     replacement.PhysicalData.Length)
            {
                found.Add(new AssetValidationIssue(
                    $"{fieldPath}.loadedSound.physicalDataByteCount",
                    $"The LoadedSound declares {replacement.PhysicalDataByteCount} byte(s), but the imported payload contains {replacement.PhysicalData.Length}.",
                    AssetValidationSeverity.Error));
            }

            int expectedSeekTableByteCount = checked(
                replacement.SeekTableCount * sizeof(uint));
            if (replacement.SeekTable is null)
            {
                if (replacement.SeekTableCount != 0)
                {
                    found.Add(new AssetValidationIssue(
                        $"{fieldPath}.loadedSound.seekTable",
                        "The LoadedSound declares seek entries without materialized seek-table bytes.",
                        AssetValidationSeverity.Error));
                }
            }
            else if (replacement.SeekTable.Length != expectedSeekTableByteCount)
            {
                found.Add(new AssetValidationIssue(
                    $"{fieldPath}.loadedSound.seekTable",
                    $"The LoadedSound declares {replacement.SeekTableCount} seek entries, but the imported seek table contains {replacement.SeekTable.Length} byte(s).",
                    AssetValidationSeverity.Error));
            }

            validation = found.ToArray();
            issues = Array.AsReadOnly(validation);
            if (validation.Any(issue =>
                    issue.Severity == AssetValidationSeverity.Error))
            {
                return false;
            }

            LoadedSound authoredReplacement =
                SoundDraft.CopyForImportedPayload(replacement);
            var candidate = new SoundDraft(current!);
            candidate.ReplaceLoadedSound(loadedSoundKey, authoredReplacement);
            if (candidate.SemanticallyEquals(new SoundDraft(current!)))
                return false;

            LoadedSound detachedReplacement =
                referencedByAnotherTargetSound
                    ? SoundDraft.CopyWithName(
                        authoredReplacement,
                        CreateCopyOnWriteLoadedSoundName(
                            identity,
                            aliasIndex,
                            fileIndex))
                    : SoundDraft.Copy(authoredReplacement);
            if (referencedByAnotherTargetSound)
            {
                candidate = new SoundDraft(current!);
                candidate.ReplaceLoadedSound(
                    loadedSoundKey,
                    detachedReplacement);
            }
            changed = PublishCompiledDefinitionCore(
                identity,
                candidate.ToAsset(),
                [detachedReplacement],
                allowedTargetProviderCollision: loadedSoundKey);
        }

        if (changed)
            AppliedAssetsChanged?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    internal bool PublishCompiledDefinition(
        TargetZoneRowIdentity identity,
        IW4.Game.Assets.BaseAsset definition,
        IReadOnlyList<IW4.Game.Assets.BaseAsset> providers)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(providers);
        bool changed;
        lock (_gate)
        {
            ThrowIfDisposedCore();
            changed = PublishCompiledDefinitionCore(
                identity,
                definition,
                providers,
                allowedTargetProviderCollision: null);
        }
        if (changed)
            AppliedAssetsChanged?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    private bool PublishCompiledDefinitionCore(
        TargetZoneRowIdentity identity,
        IW4.Game.Assets.BaseAsset definition,
        IReadOnlyList<IW4.Game.Assets.BaseAsset> providers,
        AssetKey? allowedTargetProviderCollision)
    {
        DraftState state = RequireDraft(identity);
        XAssetType assetType = state.Entry.AssetType;
        bool supportedSoundPublication = assetType == XAssetType.Sound &&
            allowedTargetProviderCollision is not null;
        if ((!supportedSoundPublication &&
             assetType is not (XAssetType.XModel or XAssetType.Font or XAssetType.Material or XAssetType.Weapon)) ||
            definition.SerializedAssetType != assetType)
        {
            throw new InvalidOperationException(
                "Only a matching XModel, Font, Material, Weapon, or validated Sound row can publish compiled dependency providers.");
        }
        object candidate = state.Adapter.CreateDraft(definition);
        if (state.SemanticallyEqualsCurrent(candidate))
            return false;
        Dictionary<AssetKey, IW4.Game.Assets.BaseAsset> prior =
            _compiledAuxiliaryProviders.TryGetValue(identity, out Dictionary<AssetKey, IW4.Game.Assets.BaseAsset>? existing)
                ? existing : [];
        IW4.Game.Assets.BaseAsset[] suppliedProviders = providers
                .GroupBy(AssetKey.FromDefinition)
                .Select(group => group.FirstOrDefault(provider =>
                        !IsReferenceProvider(provider)) ?? group.First())
                .Where(provider =>
                {
                    AssetKey key = AssetKey.FromDefinition(provider);
                    if (prior.ContainsKey(key))
                        return true;
                    if (IsCompiledProviderOwnedByOther(identity, key))
                        return true;
                    LinkAssetProvider[] liveProviders = _revision.LinkRequest.Assets
                        .Providers.Where(live => live.Key == key).ToArray();
                    if (IsReferenceProvider(provider))
                        return liveProviders.Length == 0;
                    return provider.SerializedAssetType != XAssetType.Techset ||
                        liveProviders.All(live => live.IsReferencePlaceholder);
                })
                .ToArray();
        AssetKey[] suppliedKeys = suppliedProviders
            .Select(AssetKey.FromDefinition)
            .ToArray();
        var available = prior.ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach (IW4.Game.Assets.BaseAsset provider in suppliedProviders)
            available[AssetKey.FromDefinition(provider)] = provider;
        AssetKey[] currentKeys = ReferencedAuxiliaryKeys(
            definition,
            available);
        if (suppliedKeys.Any(key => !currentKeys.Contains(key)))
        {
            throw new InvalidDataException(
                "A compiled dependency closure contains a provider that is not reachable from its root definition.");
        }
        AssetKey[] nextKeys = currentKeys
            .Concat(ReferencedAuxiliaryKeys(
                RequireDraft(identity).CreateSavedDefinition(),
                available))
            .Distinct().ToArray();
        foreach (IW4.Game.Assets.BaseAsset provider in suppliedProviders)
        {
            AssetKey key = AssetKey.FromDefinition(provider);
            bool ownedCurrent = prior.ContainsKey(key);
            bool ownedElsewhere = IsCompiledProviderOwnedByOther(identity, key);
            bool liveFullCollision = _revision.LinkRequest.Assets.Providers.Any(live =>
                live.Key == key && !live.IsReferencePlaceholder);
            if (liveFullCollision &&
                !ownedCurrent &&
                !ownedElsewhere &&
                key != allowedTargetProviderCollision)
            {
                throw new InvalidDataException(
                    $"Generated provider key '{key}' collides with an unrelated live provider.");
            }
        }
        AssetKey[] withdrawn = prior.Keys
            .Where(key => !nextKeys.Contains(key) &&
                !IsCompiledProviderOwnedByOther(identity, key))
            .ToArray();
        bool changed = PublishAppliedDefinitions(
            [(identity, definition, suppliedProviders)],
            withdrawn,
            raiseAppliedAssetsChanged: false,
            restoreTargetProvidersOnWithdrawal: true,
            allowedChangedLoadedSoundProviderKey: allowedTargetProviderCollision);
        if (changed)
        {
            Dictionary<AssetKey, IW4.Game.Assets.BaseAsset> next = prior
                .Where(pair => nextKeys.Contains(pair.Key))
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            foreach (IW4.Game.Assets.BaseAsset provider in suppliedProviders)
                next[AssetKey.FromDefinition(provider)] = provider;
            _compiledAuxiliaryProviders[identity] = next;
        }
        return changed;
    }

    private static bool IsReferenceProvider(
        IW4.Game.Assets.BaseAsset provider) =>
        provider.SerializedAssetName?.StartsWith(',') == true;

    private bool IsCompiledProviderOwnedByOther(
        TargetZoneRowIdentity identity,
        AssetKey key) =>
        _compiledAuxiliaryProviders.Any(pair =>
            pair.Key != identity && pair.Value.ContainsKey(key));

    private bool IsCompiledProviderOwned(AssetKey key) =>
        _compiledAuxiliaryProviders.Values.Any(owned => owned.ContainsKey(key));

    private bool IsD3dbspProviderRequired(AssetKey key) =>
        _d3dbspProviderKeys.Values.Any(required => required.Contains(key));

    private bool TryResolveEditableSoundPayloadCore(
        TargetZoneRowIdentity identity,
        int aliasIndex,
        int fileIndex,
        out SoundAliasListAsset? sound,
        out LoadedSound? loadedSound,
        out AssetKey loadedSoundKey,
        out bool referencedByAnotherTargetSound,
        out string reason)
    {
        sound = null;
        loadedSound = null;
        loadedSoundKey = default;
        referencedByAnotherTargetSound = false;
        DraftState state;
        try
        {
            state = RequireDraft(identity);
        }
        catch (KeyNotFoundException)
        {
            reason = "Only Sound assets owned by the current fastfile/zone can be modified.";
            return false;
        }

        if (state.Entry.AssetType != XAssetType.Sound ||
            state.Entry.Origin != WorkspaceAssetOrigin.TargetOwnedDefinition ||
            state.Entry.Access != WorkspaceAssetAccess.Editable ||
            state.Entry.TargetRowIdentity != identity)
        {
            reason = "Only Sound assets owned by the current fastfile/zone can be modified.";
            return false;
        }
        if (state.CreateCurrentDefinition() is not SoundAliasListAsset current)
        {
            reason = "The hosted target row does not contain a materialized Sound definition.";
            return false;
        }
        sound = current;
        if ((uint)aliasIndex >= (uint)current.Aliases.Count)
        {
            reason = "The selected Sound alias is no longer present.";
            return false;
        }
        SndAlias alias = current.Aliases[aliasIndex];
        if ((uint)fileIndex >= (uint)alias.SoundFiles.Count)
        {
            reason = "The selected SoundFile is no longer present.";
            return false;
        }
        SoundFile file = alias.SoundFiles[fileIndex];
        if (file.Exists == 0)
        {
            reason = "The selected SoundFile is marked as not present.";
            return false;
        }
        if (file.Type != SndAliasType.Loaded)
        {
            reason = "Streamed Sound payloads from packfileN.pak are read-only.";
            return false;
        }
        if (file.Payload is not LoadedSoundFile { LoadedSound: { } selected })
        {
            reason = "The selected SoundFile has no materialized LoadedSound definition.";
            return false;
        }
        if (selected.PhysicalData is null ||
            selected.PhysicalData.Length != selected.PhysicalDataByteCount ||
            (selected.SeekTableCount != 0 && selected.SeekTable is null) ||
            (selected.SeekTable is not null &&
             selected.SeekTable.Length != selected.SeekTableByteCount))
        {
            reason = "The selected LoadedSound payload is not fully materialized.";
            return false;
        }

        try
        {
            loadedSoundKey = AssetKey.FromDefinition(selected);
        }
        catch (ArgumentException)
        {
            reason = "The selected LoadedSound has no usable asset identity.";
            return false;
        }
        AssetKey selectedLoadedSoundKey = loadedSoundKey;
        bool targetOwned = _targetBaseAssets.Providers.Any(provider =>
                provider.Key == selectedLoadedSoundKey &&
                provider.SerializedType == XAssetType.LoadedSound &&
                !provider.IsReferencePlaceholder);
        bool authoredForCurrentSound =
            _compiledAuxiliaryProviders.TryGetValue(
                identity,
                out Dictionary<AssetKey, IW4.Game.Assets.BaseAsset>? owned) &&
            owned.TryGetValue(
                selectedLoadedSoundKey,
                out IW4.Game.Assets.BaseAsset? ownedProvider) &&
            ownedProvider is LoadedSound &&
            !IsReferenceProvider(ownedProvider);
        if (!targetOwned && !authoredForCurrentSound)
        {
            reason = "The selected LoadedSound is not owned by the current fastfile/zone.";
            return false;
        }

        var draftedSoundKeys = new HashSet<AssetKey>();
        foreach (WorkspaceAssetCatalogEntry entry in Document.Rows
            .Where(entry =>
                entry.AssetType == XAssetType.Sound &&
                entry.Origin == WorkspaceAssetOrigin.TargetOwnedDefinition &&
                entry.Access == WorkspaceAssetAccess.Editable &&
                entry.TargetRowIdentity is not null))
        {
            if (CurrentDefinitionForEntry(entry) is not SoundAliasListAsset other)
                continue;
            draftedSoundKeys.Add(AssetKey.FromDefinition(other));
            if (entry.TargetRowIdentity == identity)
                continue;
            if (!SoundDraft.LoadedSounds(other).Any(candidate =>
                    AssetKey.FromDefinition(candidate) == selectedLoadedSoundKey))
            {
                continue;
            }

            referencedByAnotherTargetSound = true;
            break;
        }

        if (!referencedByAnotherTargetSound && !Workspace.IsBlank)
        {
            IW4.Runtime.Database.DbZoneHandle targetOwner =
                Workspace.LoadedZone.Context.ZoneOwner;
            foreach (IW4.Runtime.Assets.XAssetProviderContribution provider in
                     Workspace.LoadedZone.Context.AssetPool.Slots
                         .Where(slot => slot.AssetType == XAssetType.Sound)
                         .SelectMany(slot => slot.Providers)
                         .Where(provider =>
                             provider.Owner == targetOwner &&
                             !provider.IsReferencePlaceholder &&
                             provider.Asset is SoundAliasListAsset))
            {
                var other = (SoundAliasListAsset)provider.Asset;
                AssetKey otherKey = AssetKey.FromDefinition(other);
                if (draftedSoundKeys.Contains(otherKey) ||
                    !SoundDraft.LoadedSounds(other).Any(candidate =>
                        AssetKey.FromDefinition(candidate) ==
                        selectedLoadedSoundKey))
                {
                    continue;
                }

                referencedByAnotherTargetSound = true;
                break;
            }
        }

        loadedSound = selected;
        reason = string.Empty;
        return true;
    }

    private string CreateCopyOnWriteLoadedSoundName(
        TargetZoneRowIdentity identity,
        int aliasIndex,
        int fileIndex)
    {
        string stem = $"iw4studio/sound_{identity.SerializedIndex}_" +
            $"{aliasIndex}_{fileIndex}";
        for (int suffix = 0; ; suffix = checked(suffix + 1))
        {
            string candidateName = suffix == 0
                ? stem
                : $"{stem}_{suffix}";
            if (ValidateNewAssetName(
                    XAssetType.LoadedSound,
                    candidateName) is null)
                return candidateName;
        }
    }

    internal object CloneCurrentDraft(
        TargetZoneRowIdentity identity,
        IAssetAuthoringAdapter adapter, bool saved = false)
    {
        lock (_gate)
        {
            DraftState state = RequireDraft(identity, adapter);
            return saved ? state.CloneSaved() : state.CloneCurrent();
        }
    }

    internal bool CanEditProvider(
        WorkspaceAssetCatalogEntry entry,
        IAssetAuthoringAdapter adapter)
    {
        lock (_gate)
        {
            ThrowIfDisposedCore();
            return entry.DependencyIdentity is { } identity &&
                _providerDrafts.TryGetValue(identity, out DraftState? state) &&
                ReferenceEquals(entry, state.Entry) &&
                state.Adapter.AssetType == adapter.AssetType &&
                state.Adapter.DraftType == adapter.DraftType &&
                (IsCurrentProviderDraft(state) ||
                 IsParentAuthoredLoadedSoundProvider(state));
        }
    }

    internal object CloneCurrentProviderDraft(WorkspaceDependencyAssetIdentity identity, bool saved = false)
    {
        lock (_gate)
        {
            ThrowIfDisposedCore();
            var state = _providerDrafts[identity];
            return saved ? state.CloneSaved() :
                state.Entry.AssetType == XAssetType.LoadedSound
                    ? new LoadedSoundDraft(CurrentLoadedSoundForState(state))
                    : state.CloneCurrent();
        }
    }

    internal bool IsProviderDraftChanged(WorkspaceDependencyAssetIdentity identity)
    {
        lock (_gate)
        {
            ThrowIfDisposedCore();
            DraftState state = _providerDrafts[identity];
            return state.Entry.AssetType == XAssetType.LoadedSound
                ? !SoundDraft.LoadedSoundEquals(
                    CurrentLoadedSoundForState(state),
                    (LoadedSound)state.CreateSavedDefinition())
                : state.IsChanged;
        }
    }

    internal bool PublishProviderDraft(
        WorkspaceDependencyAssetIdentity identity,
        object? candidate)
    {
        lock (_gate)
        {
            ThrowIfDisposedCore();
            DraftState state = _providerDrafts[identity];
            if (!PublishProviderDraftCore(state, candidate))
                return false;
        }

        AppliedAssetsChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    internal IReadOnlyList<ShaderUsage> CaptureShaderUsages(MaterialShaderAsset shader)
    {
        lock (_gate)
        {
            ThrowIfDisposedCore();
            return CaptureShaderUsagesCore(shader);
        }
    }

    private IReadOnlyList<ShaderUsage> CaptureShaderUsagesCore(MaterialShaderAsset shader)
    {
        var seen = new HashSet<BaseAsset>(ReferenceEqualityComparer.Instance);
        var definitions = new List<BaseAsset>();
        foreach (WorkspaceAssetCatalogEntry entry in Document.Rows.Concat(Workspace.AssetCatalog.DependencyEntries))
        {
            BaseAsset? definition = entry.Definition;
            if (definition is not (MaterialAsset or MaterialTechniqueSetAsset) ||
                !seen.Add(definition))
            {
                continue;
            }

            definitions.Add(entry.Origin == WorkspaceAssetOrigin.TargetOwnedDefinition
                ? CurrentDefinitionForEntry(entry)
                : definition);
        }

        return ShaderUsage.Capture(
            shader,
            definitions.OfType<MaterialTechniqueSetAsset>(),
            definitions.OfType<MaterialAsset>());
    }

    internal void PublishCompiledShaders(
        IReadOnlyList<(AssetEditorSession Editor, ShaderDraft ExpectedProgram, ReadOnlyMemory<byte> Bytecode)> programs,
        Action<IReadOnlyList<ShaderDraft>> beforePublish)
    {
        var candidates = new ShaderDraft[programs.Count];
        var updates = new List<(DraftState State, ShaderDraft Draft, LinkAssetProvider? Provider)>();
        var keys = new HashSet<AssetKey>();
        var sources = new List<LinkAssetProviderSource>();
        LinkAssetPool? targets = null;
        long revision;
        lock (_gate)
        {
            revision = _revision.Revision;
            for (int i = 0; i < programs.Count; i++)
            {
                var (editor, expected, bytecode) = programs[i];
                var (state, draft) = PrepareCompiledShader(editor.Entry, expected, bytecode);
                candidates[i] = draft;
                if (state.SemanticallyEqualsCurrent(draft)) continue;

                MaterialShaderAsset definition = draft.ToAsset();
                LinkAssetProvider? replacement = null;
                if (state.TargetProvider is { } provider)
                {
                    targets = ReplaceTargetProvider(targets ?? _targetBaseAssets, provider,
                        state.Entry, definition, out replacement);
                }
                else
                {
                    AssetKey key = GetEditedDefinitionKey(definition);
                    if (!keys.Add(key))
                        throw new InvalidOperationException($"The batch contains more than one edit to {key}.");
                    sources.Add(CreateEditedProviderSource(state, draft, definition, key));
                }
                updates.Add((state, draft, replacement));
            }
        }

        // Source retention can fail or block on disk. Keep it outside the workspace lock.
        beforePublish(Array.AsReadOnly(candidates));
        lock (_gate)
        {
            ThrowIfDisposedCore();
            if (revision != _revision.Revision || programs.Any(program => !program.Editor.IsDraftOpen))
                throw new InvalidOperationException("The workspace changed during compilation. Compile the shaders again.");
            if (updates.Count == 0) return;

            PublishEditedProviders(keys, sources, targets);
            foreach (var (state, draft, provider) in updates)
            {
                if (provider is not null) state.TargetProvider = provider;
                state.SetCurrent(draft, _revision.Revision);
            }
            RebuildChangeSet();
        }
        AppliedAssetsChanged?.Invoke(this, EventArgs.Empty);
    }

    private (DraftState State, ShaderDraft Candidate) PrepareCompiledShader(
        WorkspaceAssetCatalogEntry entry,
        ShaderDraft expectedProgram,
        ReadOnlyMemory<byte> bytecode)
    {
        ThrowIfDisposedCore();
        DraftState state = entry.TargetRowIdentity is { } row
            ? RequireDraft(row)
            : entry.DependencyIdentity is { } identity
                ? _providerDrafts[identity]
                : throw new InvalidOperationException("The shader has no editable provider.");
        if (!ReferenceEquals(state.Entry, entry) ||
            state.CloneCurrent() is not ShaderDraft current ||
            !ReferenceEquals(current.Revision, expectedProgram.Revision))
        {
            throw new InvalidOperationException(
                "The shader program changed after this source was opened. Reopen its current program before applying.");
        }
        if (state.TargetProvider is not null && !IsCurrentProviderDraft(state))
        {
            throw new InvalidOperationException(
                "The selected shader is no longer the target's unique provider.");
        }

        var destinations = new HashSet<ushort>();
        if (entry.Definition is MaterialShaderAsset { Data.Length: > 0 } imported)
        {
            foreach (var arg in CaptureShaderUsagesCore(imported).SelectMany(usage => usage.Pass.Args))
            {
                if (imported.Kind == MaterialShaderKind.Vertex)
                {
                    if (arg.Type == MaterialShaderArgumentType.CodeVertexConst)
                    {
                        for (int offset = 0; offset < arg.CodeConstant.RowCount; offset++)
                        {
                            if (arg.Dest + offset > RsxVertexConstantLayout.MaximumDestination)
                                throw new InvalidDataException($"Vertex constant range at c{arg.Dest} exceeds the register file.");
                            destinations.Add((ushort)(arg.Dest + offset));
                        }
                    }
                    else if (arg.Type is MaterialShaderArgumentType.MaterialVertexConst or MaterialShaderArgumentType.LiteralVertexConst)
                        destinations.Add(arg.Dest);
                }
                else if (arg.Type is MaterialShaderArgumentType.CodePixelConst or MaterialShaderArgumentType.MaterialPixelConst
                    or MaterialShaderArgumentType.LiteralPixelConst)
                    destinations.Add(arg.Dest);
            }
        }
        return (state, current.ReplaceBytecode(bytecode, destinations));
    }

    private bool PublishProviderDraftCore(DraftState state, object? candidate)
    {
        if (state.TargetProvider is not { } provider ||
            state.Entry.Definition is not { } imported ||
            !IsCurrentProviderDraft(state))
        {
            throw new InvalidOperationException(
                $"The selected {state.Entry.AssetType} is no longer the target's unique provider.");
        }

        // A null candidate restores this provider's last saved draft.
        candidate ??= state.CloneSaved();
        if (state.SemanticallyEqualsCurrent(candidate))
            return false;

        object draft = state.Adapter.CloneDraft(candidate);
        if (draft is XModelSurfsDraft surfaceDraft)
            surfaceDraft.ValidateDependentBounds(this);
        BaseAsset definition = draft is PhysPresetDraft preset && imported is PhysPresetAsset original
            ? preset.ToAsset(original)
            : state.Adapter.CreateDefinition(draft);
        LinkAssetPool assets = ReplaceTargetProvider(_targetBaseAssets, provider, state.Entry,
            definition, out LinkAssetProvider current);
        Dictionary<AssetKey, XModelSurfsDraft>? nextOverlays = null;
        Dictionary<AssetKey, XModelAsset>? nextOwners = null;
        Dictionary<AssetKey, XModelAsset>? nextBases = null;
        IReadOnlyList<SurfaceOverlayCapture>? captures = null;
        List<(DraftState State, XModelDraft Draft)>? rootUpdates = null;
        Dictionary<TargetZoneRowIdentity, XModelDraft>? rootBases = null;
        Dictionary<TargetZoneRowIdentity, XModelDraft>? rootCurrent = null;
        LinkAssetPool authored = _authoredAssets;
        if (draft is XModelSurfsDraft modelSurfs)
        {
            assets = ExpandEmbeddedSurfaceOwners(modelSurfs, assets,
                out nextOverlays, out nextOwners, out nextBases, out captures);
            authored = ExpandRootSurfaceOwners(captures, authored,
                out rootUpdates, out rootBases, out rootCurrent);
        }
        Publish(authored, _revision.LinkRequest.Roots, targetProviderAssets: assets);
        if (nextOverlays is not null)
            CommitSurfaceOwnerBounds(nextOverlays, nextOwners!, nextBases!);
        if (rootUpdates is not null)
            CommitSurfaceRootOwnerBounds(rootUpdates, rootBases!, rootCurrent!);
        state.TargetProvider = current;
        state.SetCurrent(draft, _revision.Revision);
        RebuildChangeSet();
        return true;
    }

    private LinkAssetPool ReplaceTargetProvider(LinkAssetPool assets, LinkAssetProvider provider,
        WorkspaceAssetCatalogEntry entry, BaseAsset definition, out LinkAssetProvider current)
    {
        var source = LoadedZoneLinkExtensions.CreateCapturedProviderSource(
            Workspace.LoadedZone, definition,
            entry.Definition ?? throw new InvalidOperationException("The selected provider has no imported definition."),
            provider.OriginalSerializedName, LinkAssetProviderSourceDisposition.AuthoredDetached);
        return assets.WithReplacedProvider(provider, source, out current);
    }

    private bool IsCurrentProviderDraft(DraftState state)
    {
        if (state.TargetProvider is not { } expected ||
            state.Entry.ResolvedProvider is not { } resolved ||
            state.Entry.Definition is not { } imported ||
            imported.RuntimeAddress?.AssetPoolAddress is not { } address)
        {
            return false;
        }

        LoadedXZone zone = Workspace.LoadedZone;
        return zone.Context.AssetPool.TryGetSlot(address, out var slot) &&
            slot is not null &&
            slot.ActiveProvider.Id.Value == resolved.ProviderId &&
            slot.ActiveProvider.Owner == zone.Context.ZoneOwner &&
            ReferenceEquals(slot.ActiveProvider.Asset, imported) &&
            slot.Providers.Count(provider => !provider.IsReferencePlaceholder) == 1 &&
            _revision.LinkRequest.Roots
                .Where(root => root.Asset == expected.Key)
                .Select(root => root.Intent)
                .SequenceEqual(state.Entry.TargetRowIdentity is null ? [] : [LinkRootIntent.Owned]) &&
            _revision.LinkRequest.Assets.Providers
                .Where(provider => provider.Key == expected.Key && !provider.IsReferencePlaceholder)
                .Take(2)
                .SequenceEqual([expected]);
    }

    internal IReadOnlyList<IW4.Game.Assets.BaseAsset> CaptureAppliedXModelProviders(
        TargetZoneRowIdentity identity) =>
        CaptureAppliedCompiledProviders(identity, XAssetType.XModel);

    internal IReadOnlyList<IW4.Game.Assets.BaseAsset> CaptureAppliedWeaponProviders(
        TargetZoneRowIdentity identity) =>
        CaptureAppliedCompiledProviders(identity, XAssetType.Weapon);

    private IReadOnlyList<IW4.Game.Assets.BaseAsset> CaptureAppliedCompiledProviders(
        TargetZoneRowIdentity identity,
        XAssetType expectedType)
    {
        lock (_gate)
        {
            ThrowIfDisposedCore();
            if (RequireDraft(identity).Entry.AssetType != expectedType)
                return [];
            var available = _compiledAuxiliaryProviders.TryGetValue(
                    identity,
                    out Dictionary<AssetKey, IW4.Game.Assets.BaseAsset>? owned)
                ? new Dictionary<AssetKey, IW4.Game.Assets.BaseAsset>(owned)
                : new Dictionary<AssetKey, IW4.Game.Assets.BaseAsset>();
            Dictionary<AssetKey, WorkspaceAssetCatalogEntry> currentRows =
                expectedType == XAssetType.XModel
                    ? Document.Rows.Where(row =>
                            row.TargetRowIdentity is { } rowIdentity &&
                            rowIdentity != identity &&
                            row.Origin == WorkspaceAssetOrigin.TargetOwnedDefinition &&
                            row.Access == WorkspaceAssetAccess.Editable &&
                            row.AssetType is (XAssetType.XModelSurfs or XAssetType.Material or
                                XAssetType.Image or XAssetType.Techset or XAssetType.VertexShader or
                                XAssetType.PixelShader) &&
                            (row.ContentSource == WorkspaceAssetContentSource.TargetAuthoredBaseline ||
                             _drafts.TryGetValue(rowIdentity, out DraftState? rowDraft) &&
                             rowDraft.IsChanged))
                        .ToDictionary(row => new AssetKey(
                            CanonicalAssetFamily.FromSerializedType(row.AssetType),
                            row.NormalizedName ?? throw new InvalidDataException(
                                "An authored preview provider has no asset name.")))
                    : [];
            if (currentRows.Count == 0 && available.Count == 0) return [];
            IW4.Game.Assets.BaseAsset current =
                RequireDraft(identity).CreateCurrentDefinition();
            IW4.Game.Assets.BaseAsset? ResolvePreviewProvider(AssetKey key)
            {
                if (currentRows.TryGetValue(key, out WorkspaceAssetCatalogEntry? row))
                {
                    IW4.Game.Assets.BaseAsset definition = CurrentDefinitionForEntry(row);
                    available[key] = definition;
                    return definition;
                }
                return available.TryGetValue(key, out IW4.Game.Assets.BaseAsset? provider)
                    ? provider : null;
            }
            AssetKey[] keys = expectedType == XAssetType.XModel
                ? ReferencedProviderKeys(current, ResolvePreviewProvider, traverseUnresolved: true)
                : ReferencedAuxiliaryKeys(current, available);
            return Array.AsReadOnly(keys
                .Select(key => available[key])
                .ToArray());
        }
    }

    internal bool IsDraftChanged(
        TargetZoneRowIdentity identity,
        IAssetAuthoringAdapter adapter)
    {
        lock (_gate)
            return RequireDraft(identity, adapter).IsChanged;
    }

    internal bool ApplyDraft(
        TargetZoneRowIdentity identity,
        IAssetAuthoringAdapter adapter,
        object candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        lock (_gate)
        {
            DraftState state = RequireDraft(identity, adapter);
            if (state.SemanticallyEqualsCurrent(candidate))
                return false;
            if (_compiledAuxiliaryProviders.TryGetValue(
                    identity,
                    out Dictionary<AssetKey, IW4.Game.Assets.BaseAsset>? owned))
            {
                PublishDefinitionWithAuxiliaryReconciliationCore(
                    identity,
                    state,
                    candidate,
                    owned);
            }
            else
            {
                PublishDefinitionCore(state, candidate);
            }
        }

        AppliedAssetsChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void PublishDefinitionWithAuxiliaryReconciliationCore(
        TargetZoneRowIdentity identity,
        DraftState state,
        object candidate,
        IReadOnlyDictionary<AssetKey, IW4.Game.Assets.BaseAsset> owned)
    {
        var (detachedCandidate, definition, unexpandedModel) =
            PrepareDetachedDefinition(state, candidate);
        AssetKey[] retainedKeys = ReferencedAuxiliaryKeys(definition, owned)
            .Concat(ReferencedAuxiliaryKeys(state.CreateSavedDefinition(), owned))
            .Distinct()
            .ToArray();
        IW4.Game.Assets.BaseAsset[] retainedProviders = retainedKeys
            .Select(key => owned[key])
            .ToArray();
        AssetKey[] withdrawnKeys = owned.Keys
            .Where(key => !retainedKeys.Contains(key) &&
                !IsCompiledProviderOwnedByOther(identity, key))
            .ToArray();
        _ = PublishAppliedDefinitions(
            [(identity, definition, retainedProviders)],
            withdrawnKeys,
            raiseAppliedAssetsChanged: false,
            restoreTargetProvidersOnWithdrawal: true);
        UpdateSurfaceRootOwnerDraft(identity, detachedCandidate, unexpandedModel);
        _compiledAuxiliaryProviders[identity] = retainedKeys
            .ToDictionary(key => key, key => owned[key]);
    }

    internal bool RevertDraft(
        TargetZoneRowIdentity identity,
        IAssetAuthoringAdapter adapter)
    {
        lock (_gate)
        {
            DraftState state = RequireDraft(identity, adapter);
            if (!state.IsChanged)
                return false;
            if (state.TargetProvider is not null)
                _ = PublishProviderDraftCore(state, candidate: null);
            else if (_compiledAuxiliaryProviders.ContainsKey(identity))
                RevertCompiledDefinitionCore(identity, state);
            else
                PublishDefinitionCore(state, state.CloneSaved());
        }

        AppliedAssetsChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void RevertCompiledDefinitionCore(TargetZoneRowIdentity identity, DraftState state)
    {
        if (state.Entry.AssetType == XAssetType.Sound)
        {
            RevertCompiledSoundDefinitionCore(identity, state);
            return;
        }

        IW4.Game.Assets.BaseAsset saved = state.CreateSavedDefinition();
        Dictionary<AssetKey, IW4.Game.Assets.BaseAsset> owned =
            _compiledAuxiliaryProviders.TryGetValue(identity, out Dictionary<AssetKey, IW4.Game.Assets.BaseAsset>? existing)
                ? existing : [];
        AssetKey[] savedKeys = ReferencedAuxiliaryKeys(saved, owned).ToArray();
        IW4.Game.Assets.BaseAsset[] providers = savedKeys
            .Select(key => (IW4.Game.Assets.BaseAsset)owned[key]).ToArray();
        AssetKey[] withdrawn = owned.Keys
            .Where(key => !savedKeys.Contains(key) &&
                !IsCompiledProviderOwnedByOther(identity, key))
            .ToArray();
        _ = PublishAppliedDefinitions(
            [(identity, saved, providers)],
            withdrawn,
            raiseAppliedAssetsChanged: false,
            restoreTargetProvidersOnWithdrawal: true);
        _compiledAuxiliaryProviders[identity] = savedKeys
            .ToDictionary(key => key, key => owned[key]);
    }

    private void RevertCompiledSoundDefinitionCore(
        TargetZoneRowIdentity identity,
        DraftState state)
    {
        SoundAliasListAsset saved = state.CreateSavedDefinition()
            as SoundAliasListAsset ?? throw new InvalidDataException(
                "A Sound editor's saved draft is not a Sound definition.");
        var reverted = new SoundDraft(saved);
        foreach (AssetKey key in _independentlyEditedLoadedSounds)
        {
            DraftState? loadedState = _providerDrafts.Values.FirstOrDefault(
                candidate => candidate.Entry.AssetType == XAssetType.LoadedSound &&
                    candidate.Entry.Definition is LoadedSound loaded &&
                    AssetKey.FromDefinition(loaded) == key);
            if (loadedState is not null && SoundDraft.LoadedSounds(saved).Any(
                    candidate => AssetKey.FromDefinition(candidate) == key))
                reverted.ReplaceLoadedSound(key,
                    (LoadedSound)loadedState.CreateCurrentDefinition());
        }
        saved = reverted.ToAsset();
        Dictionary<AssetKey, IW4.Game.Assets.BaseAsset> owned =
            _compiledAuxiliaryProviders.TryGetValue(
                identity,
                out Dictionary<AssetKey, IW4.Game.Assets.BaseAsset>? existing)
                ? existing
                : [];
        Dictionary<AssetKey, LoadedSound> savedLoadedSounds = SoundDraft
            .LoadedSounds(saved)
            .GroupBy(AssetKey.FromDefinition)
            .ToDictionary(
                group => group.Key,
                group => SoundDraft.Copy(group.First()));
        Dictionary<AssetKey, IW4.Game.Assets.BaseAsset> restored = owned.Keys
            .Where(key => savedLoadedSounds.ContainsKey(key) &&
                !_independentlyEditedLoadedSounds.Contains(key))
            .ToDictionary(
                key => key,
                key => (IW4.Game.Assets.BaseAsset)savedLoadedSounds[key]);
        AssetKey[] withdrawn = owned.Keys
            .Where(key => !restored.ContainsKey(key) &&
                !IsCompiledProviderOwnedByOther(identity, key))
            .ToArray();
        _ = PublishAppliedDefinitions(
            [(identity, saved, restored.Values.ToArray())],
            withdrawn,
            raiseAppliedAssetsChanged: false,
            restoreTargetProvidersOnWithdrawal: true);
        _compiledAuxiliaryProviders[identity] = restored;
    }

    private static AssetKey[] ReferencedAuxiliaryKeys(
        IW4.Game.Assets.BaseAsset? definition,
        IReadOnlyDictionary<AssetKey, IW4.Game.Assets.BaseAsset> ownedProviders) =>
        ReferencedProviderKeys(definition, key =>
            ownedProviders.TryGetValue(key, out IW4.Game.Assets.BaseAsset? provider)
                ? provider : null,
            traverseUnresolved: false);

    private static AssetKey[] ReferencedProviderKeys(
        IW4.Game.Assets.BaseAsset? definition,
        Func<AssetKey, IW4.Game.Assets.BaseAsset?> resolve,
        bool traverseUnresolved)
    {
        if (definition is null)
            return [];
        var referenced = new HashSet<AssetKey>();
        var visited = new HashSet<AssetKey>();
        var pending = new Queue<IW4.Game.Assets.BaseAsset>();
        EnqueueDependencies(definition);
        while (pending.TryDequeue(out IW4.Game.Assets.BaseAsset? dependency))
        {
            AssetKey key = AssetKey.FromDefinition(dependency);
            if (!visited.Add(key))
                continue;
            IW4.Game.Assets.BaseAsset? provider = resolve(key);
            if (provider is not null)
            {
                referenced.Add(key);
                EnqueueDependencies(provider);
            }
            else if (traverseUnresolved)
                EnqueueDependencies(dependency);
        }
        return referenced.ToArray();

        void EnqueueDependencies(IW4.Game.Assets.BaseAsset provider)
        {
            switch (provider)
            {
                case SoundAliasListAsset sound:
                    foreach (LoadedSound loadedSound in
                             SoundDraft.LoadedSounds(sound))
                    {
                        pending.Enqueue(loadedSound);
                    }
                    break;
                case IW4.Game.Assets.Weapon.WeaponAsset weapon
                    when weapon.Definition is { } weaponDefinition:
                    foreach (IW4.Game.Assets.XModel.XModelAsset model in
                             weaponDefinition.GunModels
                                 .Concat(weaponDefinition.WorldGunModels)
                                 .Concat([
                                     weaponDefinition.HandModel,
                                     weaponDefinition.WorldClipModel,
                                     weaponDefinition.RocketModel,
                                     weaponDefinition.KnifeModel,
                                     weaponDefinition.WorldKnifeModel,
                                     weaponDefinition.Projectile.Model
                                 ])
                                 .OfType<IW4.Game.Assets.XModel.XModelAsset>())
                    {
                        pending.Enqueue(model);
                    }
                    break;
                case IW4.Game.Assets.XModel.XModelAsset model:
                    foreach (IW4.Game.Assets.XModel.XModelSurfsAsset modelSurfs in
                             model.Lods.Select(lod => lod.ModelSurfs)
                                 .OfType<IW4.Game.Assets.XModel.XModelSurfsAsset>())
                    {
                        pending.Enqueue(modelSurfs);
                    }
                    foreach (IW4.Game.Assets.Material.MaterialAsset material in
                             model.Materials.OfType<IW4.Game.Assets.Material.MaterialAsset>())
                    {
                        pending.Enqueue(material);
                    }
                    if (model.PhysPreset is not null)
                        pending.Enqueue(model.PhysPreset);
                    if (model.PhysCollmap is not null)
                        pending.Enqueue(model.PhysCollmap);
                    break;
                case IW4.Game.Assets.Font.FontAsset font:
                    if (font.Material is not null)
                        pending.Enqueue(font.Material);
                    if (font.GlowMaterial is not null)
                        pending.Enqueue(font.GlowMaterial);
                    break;
                case IW4.Game.Assets.Material.MaterialAsset material:
                    if (material.TechniqueSet is not null)
                        pending.Enqueue(material.TechniqueSet);
                    foreach (IW4.Game.Assets.Image.GfxImageAsset image in
                             material.Textures.Select(texture => texture.Image)
                                 .OfType<IW4.Game.Assets.Image.GfxImageAsset>())
                    {
                        pending.Enqueue(image);
                    }
                    break;
                case IW4.Game.Assets.TechniqueSet.MaterialTechniqueSetAsset techniqueSet:
                    foreach (IW4.Game.Assets.TechniqueSet.MaterialShaderAsset shader in
                             techniqueSet.TechniqueSlots
                                 .Where(slot => slot.Technique is not null)
                                 .SelectMany(slot => slot.Technique!.Passes)
                                 .SelectMany(pass => new[]
                                     { pass.VertexShader, pass.PixelShader })
                                 .OfType<IW4.Game.Assets.TechniqueSet.MaterialShaderAsset>())
                    {
                        pending.Enqueue(shader);
                    }
                    break;
            }
        }
    }

    internal IW4.Game.Assets.BaseAsset CaptureSavedDefinition(
        TargetZoneRowIdentity identity)
    {
        lock (_gate)
            return RequireDraft(identity).CreateSavedDefinition();
    }

    internal IW4.Game.Assets.BaseAsset CaptureCurrentDefinition(
        TargetZoneRowIdentity identity)
    {
        lock (_gate)
            return RequireDraft(identity).CreateCurrentDefinition();
    }

    internal bool CommitSaveIfCurrentRevision(
        long revision,
        DbHeaderAuthoringMetadata savedHeader,
        SavedFastFile savedFile,
        Action commit)
    {
        ArgumentNullException.ThrowIfNull(savedHeader);
        ArgumentNullException.ThrowIfNull(commit);
        lock (_gate)
        {
            ThrowIfDisposedCore();
            Workspace.ThrowIfDisposed();
            if (_revision.Revision != revision)
                return false;

            FastFileSaveRevision savedRevision = _revision with
            {
                Revision = checked(revision + 1),
                HeaderMetadata = savedHeader
            };
            commit();
            _revision = savedRevision;
            _savedFile = savedFile;
            foreach (DraftState state in _drafts.Values)
                state.AcknowledgeSaved();
            foreach (DraftState state in _providerDrafts.Values.Where(state =>
                         state.Entry.AssetType == XAssetType.LoadedSound))
                state.SetCurrent(new LoadedSoundDraft(
                    CurrentLoadedSoundForState(state)), _revision.Revision);
            foreach (DraftState state in _providerDrafts.Values)
                state.AcknowledgeSaved();
            foreach ((AssetKey key, XModelAsset current) in _surfaceProviderOwnerCurrent)
                _surfaceProviderOwnerBases[key] = current;
            _surfaceGeometryOverlays.Clear();
            _surfaceRootOwnerBases.Clear();
            _surfaceRootOwnerCurrent.Clear();
            WithdrawSavedAuxiliaries();
            _addedRows.Clear();
            _changedPackageProviders.Clear();
            _addedReferenceRows.Clear();
            _promotedReferenceRows.Clear();
            _savedHeaderMetadata = _revision.HeaderMetadata;
            _savedLanguageMask = _revision.LinkRequest.LanguageMask;
            _savedScriptStrings = _revision.LinkRequest.ScriptStrings;
            RebuildChangeSet();
            return true;
        }
    }

    private void WithdrawSavedAuxiliaries()
    {
        AssetKey[] previouslyOwned = _compiledAuxiliaryProviders.Values
            .SelectMany(owned => owned.Keys)
            .Distinct()
            .ToArray();
        var retainedByIdentity = new Dictionary<TargetZoneRowIdentity,
            Dictionary<AssetKey, IW4.Game.Assets.BaseAsset>>();
        foreach ((TargetZoneRowIdentity identity, Dictionary<AssetKey, IW4.Game.Assets.BaseAsset> owned) in _compiledAuxiliaryProviders)
        {
            IW4.Game.Assets.BaseAsset current = RequireDraft(identity).CreateCurrentDefinition();
            AssetKey[] retained = ReferencedAuxiliaryKeys(current, owned);
            retainedByIdentity[identity] = retained.ToDictionary(
                key => key,
                key => owned[key]);
        }
        foreach ((TargetZoneRowIdentity identity,
            Dictionary<AssetKey, IW4.Game.Assets.BaseAsset> retained) in retainedByIdentity)
        {
            _compiledAuxiliaryProviders[identity] = retained;
        }
        AssetKey[] releasedKeys = previouslyOwned.Except(
                _compiledAuxiliaryProviders.Values.SelectMany(owned => owned.Keys))
            .ToArray();
        _d3dbspAuthoredProviderKeys.UnionWith(
            releasedKeys.Where(IsD3dbspProviderRequired));
        AssetKey[] keys = releasedKeys
            .Where(key => !IsD3dbspProviderRequired(key))
            .ToArray();
        if (keys.Length == 0)
            return;
        LinkAssetPool authored = _authoredAssets.WithoutProviders(keys);
        Publish(
            authored,
            _revision.LinkRequest.Roots,
            withdrawnTargetProviderKeys: keys.Where(key =>
                !_targetBaseAssets.Providers.Any(provider => provider.Key == key)));
    }

    internal void ThrowIfDisposed()
    {
        lock (_gate)
            ThrowIfDisposedCore();
    }

    public void Dispose()
    {
        DirectoryInfo? snapshot;
        Task? linkPreparation;
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            _preparedLink = null;
            _savedFile = null;
            _linkPreparationDelay?.Cancel();
            linkPreparation = _linkPreparationStarted ? _linkPreparationTask : null;
            foreach (var package in _packageZones)
                package.Dispose();
            _packageZones.Clear();
            snapshot = _streamSnapshot;
            _streamSnapshot = null;
            _nativeStreamPackageBase = null;
        }

        try
        {
            _cancellation.Cancel();
        }
        finally
        {
            try
            {
                linkPreparation?.GetAwaiter().GetResult();
            }
            finally
            {
                try
                {
                    Workspace.DisposeEditingSession(this);
                }
                finally
                {
                    _linkPreparationDelay?.Dispose();
                    _cancellation.Dispose();
                    if (snapshot is { Exists: true }) snapshot.Delete(recursive: true);
                }
            }
        }
    }

    private void Publish(
        LinkAssetPool authoredAssets,
        IEnumerable<LinkRoot> roots,
        IEnumerable<AssetKey>? withdrawnTargetProviderKeys = null,
        IEnumerable<AssetKey>? publishedProviderKeys = null,
        LinkAssetPool? targetProviderAssets = null,
        AssetKey? allowedChangedLoadedSoundProviderKey = null,
        bool validateRootOrder = false)
    {
        ArgumentNullException.ThrowIfNull(authoredAssets);
        var maskedTargetBaseProviderKeys = new HashSet<AssetKey>(
            _maskedTargetBaseProviderKeys);
        if (withdrawnTargetProviderKeys is not null)
            maskedTargetBaseProviderKeys.UnionWith(withdrawnTargetProviderKeys);
        if (publishedProviderKeys is not null)
            maskedTargetBaseProviderKeys.ExceptWith(publishedProviderKeys);

        targetProviderAssets ??= _targetBaseAssets;
        LinkAssetPool targetBaseAssets = targetProviderAssets.WithoutProviders(
            maskedTargetBaseProviderKeys);
        LinkAssetPool effectiveAuthoredAssets = authoredAssets.WithoutProviders(
            maskedTargetBaseProviderKeys);
        foreach (DraftState state in _providerDrafts.Values.Where(state => state.IsChanged))
        {
            if (state.TargetProvider is { } provider &&
                provider.Key != allowedChangedLoadedSoundProviderKey &&
                (maskedTargetBaseProviderKeys.Contains(provider.Key) ||
                 effectiveAuthoredAssets.Providers.Any(authored =>
                     authored.Key == provider.Key && !authored.IsReferencePlaceholder)))
            {
                throw new InvalidOperationException(
                    $"The new revision would replace unsaved edits to {provider.Key}.");
            }
        }

        ZoneLinkRequest previous = _revision.LinkRequest;
        LinkAssetPool assets = targetBaseAssets.WithHighestPrecedencePool(
            effectiveAuthoredAssets);
        var request = new ZoneLinkRequest(
            assets,
            roots,
            previous.LanguageMask,
            previous.SelectedLanguageMask,
            previous.ScriptStrings);
        if (validateRootOrder)
            _ = ZoneLinker.ProjectDependencyRootOrder(request);
        var revision = new FastFileSaveRevision(
            checked(_revision.Revision + 1),
            _revision.HeaderMetadata,
            request);
        _authoredAssets = effectiveAuthoredAssets;
        _targetBaseAssets = targetProviderAssets;
        _maskedTargetBaseProviderKeys = maskedTargetBaseProviderKeys;
        _revision = revision;
        _requiresDependencyRootOrder |= validateRootOrder;
    }

    private void PublishDefinitionCore(DraftState state, object candidate)
    {
        var (detachedCandidate, definition, unexpandedModel) =
            PrepareDetachedDefinition(state, candidate);
        AssetKey currentKey = GetEditedDefinitionKey(state.CreateCurrentDefinition());
        AssetKey candidateKey = GetEditedDefinitionKey(definition);
        if (candidateKey != currentKey)
        {
            throw new InvalidDataException(
                "An editor cannot change a hosted asset's stable identity.");
        }

        LinkAssetProviderSource provider = CreateEditedProviderSource(state, detachedCandidate, definition, candidateKey);
        if (detachedCandidate is XModelSurfsDraft modelSurfs)
        {
            LinkAssetPool authoredAssets = _authoredAssets.WithoutProviders([candidateKey])
                .WithHighestPrecedenceProviders([provider]);
            LinkAssetPool targetAssets = ExpandEmbeddedSurfaceOwners(modelSurfs, _targetBaseAssets,
                out var nextOverlays, out var nextOwners, out var nextBases, out var captures);
            authoredAssets = ExpandRootSurfaceOwners(captures,
                authoredAssets, out var rootUpdates, out var rootBases, out var rootCurrent);
            Publish(authoredAssets, _revision.LinkRequest.Roots,
                publishedProviderKeys: [candidateKey], targetProviderAssets: targetAssets);
            CommitSurfaceOwnerBounds(nextOverlays, nextOwners, nextBases);
            CommitSurfaceRootOwnerBounds(rootUpdates, rootBases, rootCurrent);
        }
        else
        {
            PublishEditedProviders([candidateKey], [provider]);
        }
        state.SetCurrent(detachedCandidate, _revision.Revision);
        UpdateSurfaceRootOwnerDraft(state.Identity, detachedCandidate, unexpandedModel);
        RebuildChangeSet();
    }

    private (object Draft, IW4.Game.Assets.BaseAsset Definition, XModelDraft? UnexpandedModel)
        PrepareDetachedDefinition(DraftState state, object candidate)
    {
        object detachedCandidate = state.Adapter.CloneDraft(candidate);
        if (detachedCandidate is XModelSurfsDraft surfaceDraft)
            surfaceDraft.ValidateDependentBounds(this);
        XModelDraft? unexpandedModel = null;
        if (detachedCandidate is XModelDraft modelDraft)
        {
            XModelAsset expanded = PreserveActiveSurfaceBounds(
                state, modelDraft.ToAsset(), out unexpandedModel);
            if (unexpandedModel is not null)
                detachedCandidate = new XModelDraft(expanded);
        }
        IW4.Game.Assets.BaseAsset definition = state.Adapter.CreateDefinition(
            detachedCandidate);
        return (detachedCandidate, definition, unexpandedModel);
    }

    private void UpdateSurfaceRootOwnerDraft(
        TargetZoneRowIdentity identity, object detachedCandidate, XModelDraft? unexpandedModel)
    {
        if (detachedCandidate is not XModelDraft model ||
            (unexpandedModel is null && !_surfaceRootOwnerBases.ContainsKey(identity)))
            return;

        _surfaceRootOwnerBases[identity] = unexpandedModel ?? model;
        _surfaceRootOwnerCurrent[identity] = model;
    }

    private LinkAssetProviderSource CreateEditedProviderSource(DraftState state, object detachedCandidate,
        BaseAsset definition, AssetKey candidateKey) => detachedCandidate switch
        {
            _ when _packageDefinitionOwners.TryGetValue(candidateKey, out var owner) &&
                state.Entry.Definition is { } packaged && detachedCandidate is not ImageDraft { RetainsOriginalPixels: false } =>
                LoadedZoneLinkExtensions.CreateCapturedProviderSource(owner, definition, packaged, state.Entry.OriginalName,
                    LinkAssetProviderSourceDisposition.AuthoredDetached),
            ImageDraft image => CreateEditedImageProviderSource(state, image, definition),
            XModelSurfsDraft when !Workspace.IsBlank &&
                state.Identity.SerializedIndex < Workspace.InitialLinkRequest.Roots.Count &&
                state.Entry.Definition is XModelSurfsAsset imported =>
                LoadedZoneLinkExtensions.CreateCapturedProviderSource(
                    Workspace.LoadedZone, definition, imported, state.Entry.OriginalName,
                    LinkAssetProviderSourceDisposition.AuthoredDetached),
            PhysCollmapDraft when !Workspace.IsBlank &&
                state.Identity.SerializedIndex < Workspace.InitialLinkRequest.Roots.Count &&
                state.Entry.Definition is PhysCollmapAsset imported =>
                LoadedZoneLinkExtensions.CreateCapturedProviderSource(
                    Workspace.LoadedZone, definition, imported, state.Entry.OriginalName,
                    LinkAssetProviderSourceDisposition.AuthoredDetached),
            VehicleDraft when !Workspace.IsBlank &&
                state.Identity.SerializedIndex < Workspace.InitialLinkRequest.Roots.Count &&
                state.Entry.Definition is VehicleDefAsset imported =>
                LoadedZoneLinkExtensions.CreateCapturedProviderSource(
                    Workspace.LoadedZone, definition, imported, state.Entry.OriginalName,
                    LinkAssetProviderSourceDisposition.AuthoredDetached),
            _ => new LinkAssetProviderSource(definition).AsAuthoredDetached()
        };

    private void PublishEditedProviders(IReadOnlyCollection<AssetKey> keys,
        IReadOnlyList<LinkAssetProviderSource> sources, LinkAssetPool? targets = null)
    {
        if (targets is not null || _authoredAssetsValue is not null || sources.Any(source => source.ImportResolver is not null))
        {
            LinkAssetPool authored = sources.Count == 0 ? _authoredAssets
                : _authoredAssets.WithoutProviders(keys).WithHighestPrecedenceProviders(sources);
            Publish(authored, _revision.LinkRequest.Roots, publishedProviderKeys: keys, targetProviderAssets: targets);
            return;
        }

        // These definitions use no imported storage identities. Only the changed
        // providers need plans until a consumer requests the composed revision.
        LinkAssetPool edits = _detachedEdits is null ? new LinkAssetPool(sources)
            : _detachedEdits.WithoutProviders(keys).WithHighestPrecedenceProviders(sources);
        ZoneLinkRequest original = Workspace.InitialLinkRequest;
        ZoneLinkRequest previous = _revision.LinkRequest;
        var request = new ZoneLinkRequest(
            new Lazy<LinkAssetPool>(() => original.Assets.WithHighestPrecedencePool(edits)),
            previous.Roots, previous.LanguageMask, previous.SelectedLanguageMask, previous.ScriptStrings);
        _revision = new FastFileSaveRevision(checked(_revision.Revision + 1), _revision.HeaderMetadata, request);
        _detachedEdits = edits;
    }

    private static AssetKey GetEditedDefinitionKey(BaseAsset definition) =>
        definition is GfxImageAsset { Name: { } name }
            ? AssetKey.FromWireName(
                CanonicalAssetFamily.FromSerializedType(XAssetType.Image),
                DbLoadExecutionContext.NormalizeLoadedAssetName(name))
            : AssetKey.FromDefinition(definition);

    private LinkAssetProviderSource CreateEditedImageProviderSource(
        DraftState state,
        ImageDraft draft,
        BaseAsset definition)
    {
        string? serializedName = state.Entry.OriginalName;
        if (draft.RetainsOriginalPixels && !Workspace.IsBlank &&
            state.Identity.SerializedIndex < Workspace.InitialLinkRequest.Roots.Count &&
            state.Entry.Definition is BaseAsset importedDefinition)
        {
            return LoadedZoneLinkExtensions.CreateCapturedProviderSource(
                Workspace.LoadedZone, definition, importedDefinition, serializedName,
                LinkAssetProviderSourceDisposition.AuthoredDetached);
        }

        return new LinkAssetProviderSource(definition, serializedName: serializedName)
            .AsAuthoredDetached();
    }

    private void AddInitialDraft(
        WorkspaceAssetCatalogEntry entry,
        AssetAuthoringAdapterRegistry adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        if (entry.TargetRowIdentity is not { } identity ||
            entry.Access != WorkspaceAssetAccess.Editable ||
            entry.Definition is not { } definition)
            return;

        if (adapters.TryGetAdapter(entry.AssetType, out IAssetAuthoringAdapter? adapter) ||
            entry.AssetType == XAssetType.Techset)
        {
            _drafts.Add(identity, new DraftState(entry,
                adapter ?? adapters.AdapterForNewDefinition(definition)));
        }
    }

    private IAssetAuthoringAdapter RequireHostedAdapter(
        IW4.Game.Assets.BaseAsset definition)
    {
        AssetAuthoringAdapterRegistry registry =
            AssetAuthoringAdapterRegistry.CreateDefault();
        return registry.RequireAdapter(definition.SerializedAssetType);
    }

    private DraftState RequireDraft(TargetZoneRowIdentity identity) =>
        _drafts.TryGetValue(identity, out DraftState? state)
            ? state
            : throw new KeyNotFoundException(
                $"Target row {identity.SerializedIndex} has no hosted editor state.");

    private DraftState RequireDraft(
        TargetZoneRowIdentity identity,
        IAssetAuthoringAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        DraftState state = RequireDraft(identity);
        if (state.Adapter.AssetType != adapter.AssetType ||
            state.Adapter.DraftType != adapter.DraftType)
        {
            throw new InvalidOperationException(
                "The editor adapter does not own this target row.");
        }

        return state;
    }

    private void RebuildChangeSet()
    {
        IEnumerable<AssetRowChange> modified = _drafts.Values
            .Where(state => state.IsChanged &&
                !_addedRows.ContainsKey(state.Identity) &&
                !_addedReferenceRows.ContainsKey(state.Identity) &&
                !_promotedReferenceRows.ContainsKey(state.Identity))
            .Select(state => state.CreateChange());
        IEnumerable<AssetRowChange> added = _addedRows.Select(value =>
        {
            if (_drafts.TryGetValue(value.Key, out DraftState? state))
                return state.CreateAddedChange(value.Value);
            var entry = Document.GetRow(value.Key);
            return new AssetRowChange(value.Key, entry.AssetType, entry.OriginalName, entry.Origin,
                value.Value, value.Value, AssetRowChangeKind.Added);
        });
        IEnumerable<AssetRowChange> addedReferences = _addedReferenceRows.Select(value =>
        {
            if (_drafts.TryGetValue(value.Key, out DraftState? promoted))
                return promoted.CreateAddedChange(value.Value);
            WorkspaceAssetCatalogEntry entry = Document.GetRow(value.Key);
            return new AssetRowChange(
                value.Key,
                entry.AssetType,
                entry.OriginalName,
                entry.Origin,
                value.Value,
                value.Value,
                AssetRowChangeKind.Added);
        });
        IEnumerable<AssetRowChange> promotedReferences = _promotedReferenceRows.Select(value =>
        {
            WorkspaceAssetCatalogEntry entry = Document.GetRow(value.Key);
            long lastChangedRevision = _drafts.TryGetValue(value.Key, out DraftState? state) &&
                state.IsChanged
                    ? Math.Max(value.Value, state.CreateChange().LastChangedRevision)
                    : value.Value;
            return new AssetRowChange(
                value.Key,
                entry.AssetType,
                entry.OriginalName,
                entry.Origin,
                value.Value,
                lastChangedRevision);
        });
        _changeSet = new AssetChangeSet(
            modified.Concat(added).Concat(addedReferences).Concat(promotedReferences),
            _providerDrafts.Values.Count(state => state.IsChanged) + _changedPackageProviders.Count);
        ScheduleLinkPreparation();
    }

    private void ScheduleLinkPreparation()
    {
        // Called under _gate after applied state changes. A running freeze cannot
        // be cancelled, but every save joins the same immutable original pool.
        // Later revisions still use the same original providers. Only reverting
        // the entire change set should cancel a pending freeze.
        if (_linkPreparationStarted || (!_changeSet.IsEmpty && _linkPreparationTask != null))
            return;

        _linkPreparationDelay?.Cancel();
        _linkPreparationDelay?.Dispose();
        _linkPreparationDelay = null;
        _linkPreparationTask = null;
        if (_changeSet.IsEmpty || Workspace.IsBlank ||
            Workspace.InitialLinkRequest.AreAssetsPrepared)
            return;

        var delay = new CancellationTokenSource();
        _linkPreparationDelay = delay;
        _linkPreparationTask = PrepareLinkPoolAfterDelayAsync(delay.Token);
    }

    private async Task PrepareLinkPoolAfterDelayAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(LinkPreparationDelay, cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_disposed || _changeSet.IsEmpty ||
                    Workspace.InitialLinkRequest.AreAssetsPrepared)
                    return;
                _linkPreparationStarted = true;
            }

            _ = Workspace.InitialLinkRequest.Assets;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception)
        {
            // Lazy retains the failure so an attempted save reports the cause.
        }
    }

    private bool HasPendingHeaderPropertiesChangeCore() =>
        _revision.HeaderMetadata != _savedHeaderMetadata ||
        _revision.LinkRequest.LanguageMask != _savedLanguageMask;

    private bool HasPendingScriptStringChangeCore()
    {
        IReadOnlyList<string?> current = _revision.LinkRequest.ScriptStrings;
        return current.Count != _savedScriptStrings.Count ||
            !current.SequenceEqual(_savedScriptStrings, StringComparer.Ordinal);
    }

    private sealed class DraftState
    {
        private object? _saved;
        private object? _current;
        private LinkAssetProvider? _targetProvider;
        private bool _targetProviderResolved;
        private long? _firstChangedRevision;
        private long _lastChangedRevision;

        public DraftState(
            WorkspaceAssetCatalogEntry entry,
            IAssetAuthoringAdapter adapter)
        {
            Entry = entry;
            Adapter = adapter;
            if (entry.Definition is null)
                throw new InvalidDataException(
                    "A hosted editor state requires a detached definition.");
            // Stored drafts are immutable snapshots: every outward edit and
            // definition capture clones before use, while SetCurrent replaces
            // rather than mutates. Share the identical initial state until the
            // first authored replacement is published.
        }

        private object Saved => _saved ??= Adapter.CreateDraft(
            Entry.Definition ?? throw new InvalidDataException(
                "A hosted editor state requires a detached definition."));
        private object Current => _current ??= Saved;

        public WorkspaceAssetCatalogEntry Entry { get; }
        public IAssetAuthoringAdapter Adapter { get; }
        public LinkAssetProvider? TargetProvider
        {
            get
            {
                if (!_targetProviderResolved)
                {
                    _targetProvider = Entry.TargetProvider;
                    _targetProviderResolved = true;
                }
                return _targetProvider;
            }
            set
            {
                _targetProvider = value;
                _targetProviderResolved = true;
            }
        }
        public TargetZoneRowIdentity Identity =>
            Entry.TargetRowIdentity ?? throw new InvalidDataException(
                "This editor state does not represent a target row.");
        public bool IsChanged => _current is not null &&
            !ReferenceEquals(Saved, _current) &&
            !Adapter.SemanticallyEquals(Saved, _current);

        public object CloneCurrent() => Adapter.CloneDraft(Current);
        public SoundDraft CurrentSoundDraft => Current as SoundDraft ??
            throw new InvalidOperationException("This state does not host a Sound draft.");
        public object CloneSaved() => Adapter.CloneDraft(Saved);
        public bool SemanticallyEqualsCurrent(object value) =>
            Adapter.SemanticallyEquals(Current, value);
        public IW4.Game.Assets.BaseAsset CreateCurrentDefinition() =>
            Adapter.CreateDefinition(Adapter.CloneDraft(Current));
        public IW4.Game.Assets.BaseAsset CreateSavedDefinition() =>
            Adapter.CreateDefinition(Adapter.CloneDraft(Saved));

        public void SetCurrent(object value, long revision)
        {
            _ = Saved;
            _current = Adapter.CloneDraft(value);
            if (_current is ShaderDraft shader)
                _current = shader.WithNewRevision();
            if (IsChanged)
            {
                _firstChangedRevision ??= revision;
                _lastChangedRevision = revision;
            }
            else
            {
                _firstChangedRevision = null;
                _lastChangedRevision = 0;
            }
        }

        public void AcknowledgeSaved()
        {
            if (_current is not null)
                _saved = _current;
            _firstChangedRevision = null;
            _lastChangedRevision = 0;
        }

        public AssetRowChange CreateChange()
        {
            if (_firstChangedRevision is not { } firstChanged)
                throw new InvalidOperationException("The row has no pending change.");
            return new AssetRowChange(
                Identity,
                Entry.AssetType,
                Entry.OriginalName,
                Entry.Origin,
                firstChanged,
                _lastChangedRevision);
        }

        public AssetRowChange CreateAddedChange(long firstAddedRevision) =>
            new(
                Identity,
                Entry.AssetType,
                Entry.OriginalName,
                Entry.Origin,
                firstAddedRevision,
                Math.Max(firstAddedRevision, _lastChangedRevision),
                AssetRowChangeKind.Added);
    }

    private void ThrowIfDisposedCore()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(FastFileEditingSession));
    }
}

/// <summary>One immutable canonical-link revision captured by Save As.</summary>
internal sealed record FastFileSaveRevision(
    long Revision,
    DbHeaderAuthoringMetadata HeaderMetadata,
    ZoneLinkRequest LinkRequest);
