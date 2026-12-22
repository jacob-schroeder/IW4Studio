using IW4.Formats.D3dbsp;
using IW4.Game.Assets;
using IW4.Game.Assets.Font;
using IW4.Game.Assets.Menu;
using IW4.Game.Assets.Sound;
using IW4.Game.Assets.Weapon;
using IW4.Game.Assets.XModel;
using IW4.Formats.XModel;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Studio.Documents.MenuEditing;
using IW4.Studio.Fx;

namespace IW4.Studio.Documents;

public interface IAssetAuthoringAdapter
{
    XAssetType AssetType { get; }
    Type DraftType { get; }
    object CreateDraft(BaseAsset definition);
    object CloneDraft(object draft);
    BaseAsset CreateDefinition(object draft);
    bool SemanticallyEquals(object left, object right);
    IReadOnlyList<AssetValidationIssue> Validate(object draft);
}

public abstract class AssetAuthoringAdapter<TAsset, TDraft> : IAssetAuthoringAdapter
    where TAsset : BaseAsset where TDraft : notnull
{
    public abstract XAssetType AssetType { get; }
    public Type DraftType => typeof(TDraft);
    public abstract TDraft CreateDraft(TAsset definition);
    public abstract TAsset CreateDefinition(TDraft draft);
    public abstract TDraft CloneDraft(TDraft draft);
    public virtual bool SemanticallyEquals(TDraft left, TDraft right) => EqualityComparer<TDraft>.Default.Equals(left, right);
    public virtual IReadOnlyList<AssetValidationIssue> Validate(TDraft draft) => [];

    object IAssetAuthoringAdapter.CreateDraft(BaseAsset definition) => CreateDraft((TAsset)definition);
    BaseAsset IAssetAuthoringAdapter.CreateDefinition(object draft) => CreateDefinition((TDraft)draft);
    object IAssetAuthoringAdapter.CloneDraft(object draft) => CloneDraft((TDraft)draft);
    bool IAssetAuthoringAdapter.SemanticallyEquals(object left, object right) => SemanticallyEquals((TDraft)left, (TDraft)right);
    IReadOnlyList<AssetValidationIssue> IAssetAuthoringAdapter.Validate(object draft) => Validate((TDraft)draft);
}

internal abstract class DefinitionAdapter(XAssetType type, Type model) : IAssetAuthoringAdapter
{
    public XAssetType AssetType { get; } = type;
    public Type DraftType { get; } = model;
    public abstract BaseAsset CreateDefinition(object draft);
    public object CreateDraft(BaseAsset definition) => CreateDefinition(definition);
    public object CloneDraft(object draft) => CreateDefinition(draft);
    public bool SemanticallyEquals(object left, object right) =>
        ReferenceEquals(CreateDefinition(left), CreateDefinition(right));
    public IReadOnlyList<AssetValidationIssue> Validate(object draft)
    {
        CreateDefinition(draft);
        return [];
    }
}

// A D3DBSP edit replaces a synchronized compiled group. Its detached
// definition has no individual schema editing surface.
internal sealed class D3dbspAssetAdapter : DefinitionAdapter
{
    public D3dbspAssetAdapter(XAssetType assetType) : base(assetType, typeof(BaseAsset))
    {
        if (!D3dbspAssetTypeFacts.IsMultiplayerType(assetType)) throw new ArgumentOutOfRangeException(nameof(assetType));
    }

    public override BaseAsset CreateDefinition(object draft) =>
        draft is BaseAsset model && model.SerializedAssetType == AssetType ? model :
            throw new InvalidDataException($"The {AssetType} D3DBSP adapter received a different asset type.");
}

public abstract class AssetEditorSurface
{
    public WorkspaceAssetCatalogEntry Entry { get; }
    public BaseAsset? Definition { get; }

    protected AssetEditorSurface(WorkspaceAssetCatalogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        (Entry, Definition) = (entry, entry.Definition);
    }

    protected AssetEditorSurface(WorkspaceAssetCatalogEntry entry, BaseAsset definition)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(definition);
        (Entry, Definition) = (entry, definition);
    }
}

public sealed class StructuralAssetInspector : AssetEditorSurface
{
    private StructuralAssetInspector(WorkspaceAssetCatalogEntry entry, string reason) : base(entry) { Reason = reason; }
    private StructuralAssetInspector(WorkspaceAssetCatalogEntry entry, string reason, BaseAsset definition) : base(entry, definition) { Reason = reason; }
    public string Reason { get; }
    public bool HasWritableEditor => false;
    public static StructuralAssetInspector Create(WorkspaceAssetCatalogEntry entry, string reason) =>
        new(entry, reason);
    internal static StructuralAssetInspector Create(WorkspaceAssetCatalogEntry entry, string reason, BaseAsset definition) =>
        new(entry, reason, definition);
}

public sealed class AssetAuthoringAdapterRegistry
{
    private readonly Dictionary<XAssetType, IAssetAuthoringAdapter> registered = new();
    public IReadOnlyList<XAssetType> AddableAssetTypes => NewAssetDefinitionFactory.SupportedAssetTypes;

    public static AssetAuthoringAdapterRegistry CreateDefault()
    {
        IAssetAuthoringAdapter[] standard =
        [
            new RawFileAdapter(), new StringTableAdapter(), new LocalizeAdapter(),
            new PhysPresetAdapter(), new PhysCollmapAdapter(), new MenuAdapter(),
            new MenuFileAdapter(), new MaterialAdapter(), new ShaderAdapter(XAssetType.VertexShader),
            new ShaderAdapter(XAssetType.PixelShader), new ImageAdapter(), new XModelAdapter(),
            new XModelSurfsAdapter(), new FontAdapter(), new FxAdapter(), new ImpactFxAdapter(),
            new WeaponAdapter(), new StructuredDataAdapter(), new SoundAdapter(), new LoadedSoundAdapter(),
            new SndCurveAdapter(), new LeaderboardAdapter(), new AddonMapEntsAdapter(),
            new TracerAdapter(), new VehicleAdapter()
        ];
        var result = new AssetAuthoringAdapterRegistry();
        foreach (var item in standard) result.Register(item);
        foreach (var type in D3dbspAssetTypeFacts.MultiplayerTypes) result.Register(new D3dbspAssetAdapter(type));
        return result;
    }

    public void Register(IAssetAuthoringAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        if (registered.TryAdd(adapter.AssetType, adapter)) return;
        throw new InvalidOperationException($"An adapter for {adapter.AssetType} is already registered.");
    }

    public bool TryGetAdapter(XAssetType type, out IAssetAuthoringAdapter? adapter) =>
        registered.TryGetValue(type, out adapter);
    public IAssetAuthoringAdapter RequireAdapter(XAssetType type) =>
        registered.GetValueOrDefault(type) ?? throw new KeyNotFoundException($"No adapter for {type}.");

    public WorkspaceAssetCatalogEntry AddAsset(FastFileEditingSession session, XAssetType type, string name)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var model = NewAssetDefinitionFactory.Create(type, name);
        return session.AddAsset(model, AdapterForNewDefinition(model));
    }

    internal IAssetAuthoringAdapter AdapterForNewDefinition(BaseAsset definition) =>
        registered.GetValueOrDefault(definition.SerializedAssetType) ?? new DetachedDefinitionAdapter(definition);

    // Unsupported existing definitions stay in the session without gaining a
    // registered writable surface.
    private sealed class DetachedDefinitionAdapter(BaseAsset definition)
        : DefinitionAdapter(definition.SerializedAssetType, definition.GetType())
    {
        public override BaseAsset CreateDefinition(object draft)
        {
            if (ReferenceEquals(definition, draft)) return definition;
            if (definition is MaterialTechniqueSetAsset && draft is MaterialTechniqueSetAsset other &&
                AssetKey.FromDefinition(other) == AssetKey.FromDefinition(definition)) return other;
            throw new InvalidDataException($"The {AssetType} draft must retain its target identity.");
        }
    }

    public AssetEditorSurface CreateSurface(FastFileEditingSession session, WorkspaceAssetCatalogEntry entry) =>
        Open(session, entry, null, false);

    public AssetEditorSurface CreateReadOnlySurface(FastFileEditingSession session,
        WorkspaceAssetCatalogEntry entry, BaseAsset? definition = null) =>
        Open(session, entry, definition, true);

    private AssetEditorSurface Open(FastFileEditingSession session, WorkspaceAssetCatalogEntry entry,
        BaseAsset? definition, bool inspect)
    {
        const string reason = "No detached authoring adapter is available.";
        var type = entry.AssetType;
        definition ??= type == XAssetType.Techset && entry.Origin == WorkspaceAssetOrigin.TargetOwnedDefinition &&
            entry.Access == WorkspaceAssetAccess.Editable && entry.TargetRowIdentity is { } row && entry.HasDefinition
            ? session.CaptureCurrentDefinition(row) : entry.Definition;
        if (definition == null) return StructuralAssetInspector.Create(entry, reason);
        if (inspect && definition.SerializedAssetType != type)
            throw new ArgumentException("The read-only definition must match the catalog entry's asset type.", nameof(definition));
        if (!registered.TryGetValue(type, out var adapter)) return StructuralAssetInspector.Create(entry, reason, definition);

        var access = inspect ? WorkspaceAssetAccess.ReadOnly : entry.Access;
        if (access == WorkspaceAssetAccess.Editable && entry.DependencyIdentity != null && !session.CanEditProvider(entry, adapter))
            access = WorkspaceAssetAccess.ReadOnly;
        if (definition is LoadedSound payload) definition = SoundDraft.Copy(payload);
        else if (definition is SoundAliasListAsset aliases) definition = SoundDraft.CopyDetached(aliases);
        return new AssetEditorSession(session, entry, adapter, definition, access);
    }
}
