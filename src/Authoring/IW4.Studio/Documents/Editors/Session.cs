using IW4.Formats.XModel;
using IW4.Game.Assets;
using IW4.Game.Assets.Font;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.Sound;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Assets.Weapon;
using IW4.Game.Assets.XModel;
using IW4.Game.Zone;
using IW4.Linker.Contracts;

namespace IW4.Studio.Documents;

public sealed class AssetEditorValidationState
{
    internal AssetEditorValidationState(IEnumerable<AssetValidationIssue> issues) =>
        Issues = Array.AsReadOnly(issues.ToArray());

    public IReadOnlyList<AssetValidationIssue> Issues { get; }
    public bool HasErrors => Issues.Any(issue => issue.Severity == AssetValidationSeverity.Error);
}

public sealed partial class AssetEditorSession : AssetEditorSurface
{
    private readonly FastFileEditingSession _session;
    private readonly IAssetAuthoringAdapter _adapter;
    private readonly TargetZoneRowIdentity? _rowIdentity;
    private readonly WorkspaceDependencyAssetIdentity? _providerIdentity;
    private readonly object? _readOnlyDraft;
    private bool _closed;

    internal AssetEditorSession(FastFileEditingSession session, WorkspaceAssetCatalogEntry entry,
        IAssetAuthoringAdapter adapter, BaseAsset definition, WorkspaceAssetAccess mode) : base(entry, definition)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(adapter);
        if (mode != WorkspaceAssetAccess.ReadOnly && mode != entry.Access)
            throw new ArgumentException("Only read-only access can override a catalog entry's access.", nameof(mode));

        (_adapter, _session, Mode) = (adapter, session, mode);
        if (!CanEdit)
        {
            var original = adapter.CreateDraft(definition);
            _readOnlyDraft = adapter.CloneDraft(original);
            Validation = new(adapter.Validate(original));
            return;
        }
        (_rowIdentity, _providerIdentity) = (entry.TargetRowIdentity, entry.DependencyIdentity);
        if (_rowIdentity is null && _providerIdentity is null)
            throw new InvalidDataException("An editable editor requires a stable target row or provider.");
        Validation = new(adapter.Validate(CloneCurrentDraft()));
    }

    public WorkspaceAssetAccess Mode { get; }
    public bool CanEdit => Mode == WorkspaceAssetAccess.Editable;
    public AssetEditorValidationState Validation { get; private set; }
    public FastFileWorkspace Workspace => _session.Workspace;
    public TargetZoneRowIdentity? RowIdentity => _rowIdentity;
    public WorkspaceDependencyAssetIdentity? ProviderIdentity => _providerIdentity;
    public bool IsDraftOpen => !_closed && CanEdit;
    public bool HasUnsavedChanges => !_closed && (
        RowIdentity is { } row && _session.IsDraftChanged(row, _adapter) ||
        ProviderIdentity is { } provider && _session.IsProviderDraftChanged(provider));

    public event EventHandler? WorkspaceAssetsChanged
    {
        add { _session.AppliedAssetsChanged += value; _session.TargetRowsChanged += value; }
        remove { _session.AppliedAssetsChanged -= value; _session.TargetRowsChanged -= value; }
    }

    // Closing this view leaves document draft state with the editing session.
    public void Close() => _closed = true;
    private void ThrowIfClosed() { if (_closed) throw new ObjectDisposedException(nameof(AssetEditorSession)); }

    private void CheckWritable()
    {
        if (!CanEdit) throw new InvalidOperationException("This asset is not editable.");
        ThrowIfClosed();
    }

    private object CloneCurrentDraft(bool saved = false) => (_rowIdentity, _providerIdentity) switch
    {
        ({ } row, _) => _session.CloneCurrentDraft(row, _adapter, saved),
        (_, { } provider) => _session.CloneCurrentProviderDraft(provider, saved),
        _ => _adapter.CloneDraft(_readOnlyDraft ?? throw new InvalidOperationException("This editor has no draft."))
    };

    public T ReadDraft<T>() where T : notnull => OpenDraft<T>();
    public T OpenDraft<T>() where T : notnull => ReadVersion<T>(false);
    public T ReadSavedDraft<T>() where T : notnull => ReadVersion<T>(true);
    private T ReadVersion<T>(bool saved)
    {
        ThrowIfClosed();
        return (T)CloneCurrentDraft(saved);
    }

    public bool CandidateMatchesCurrent<T>(T candidate) where T : notnull
    {
        ThrowIfClosed();
        ArgumentNullException.ThrowIfNull(candidate);
        return _adapter.SemanticallyEquals(CloneCurrentDraft(), candidate);
    }

    public AssetEditorValidationState ValidateCandidate<T>(T candidate) where T : notnull
    {
        ThrowIfClosed();
        return new(_adapter.Validate(candidate));
    }

    public AssetEditorValidationState RefreshValidation()
    {
        ThrowIfClosed();
        return Validation = new(_adapter.Validate(CloneCurrentDraft()));
    }

    private bool ProviderChange(object? draft) => _session.PublishProviderDraft(
        _providerIdentity ?? throw new InvalidOperationException("This editor has no writable provider."), draft);

    public bool Apply<T>(Action<T> mutation) where T : notnull
    {
        CheckWritable();
        ArgumentNullException.ThrowIfNull(mutation);
        var working = CloneCurrentDraft();
        mutation((T)working);
        var state = new AssetEditorValidationState(_adapter.Validate(working));
        if (state.HasErrors) return false;
        bool committed = RowIdentity is { } id ? _session.ApplyDraft(id, _adapter, working) : ProviderChange(working);
        Validation = state;
        return committed;
    }

    public T ApplyAndRead<T>(Action<T> mutation) where T : notnull => ApplyAndRead(mutation, out _);
    public T ApplyAndRead<T>(Action<T> mutation, out bool changed) where T : notnull
    {
        changed = Apply(mutation);
        return ReadDraft<T>();
    }

    public bool Revert() => RevertDraft();
    public bool RevertDraft()
    {
        if (!IsDraftOpen) return false;
        var result = _adapter.AssetType == XAssetType.LoadedSound ? _session.RevertLoadedSound(Entry) :
            RowIdentity is { } id ? _session.RevertDraft(id, _adapter) : ProviderChange(null);
        Validation = new(_adapter.Validate(CloneCurrentDraft()));
        return result;
    }

    public IReadOnlyList<PhysPresetUsage> CapturePhysPresetUsages() => PhysPresetUsage.Capture(_session, this);
    public IReadOnlyList<ShaderUsage> CaptureShaderUsages()
    {
        ThrowIfClosed();
        if (Definition is MaterialShaderAsset program) return _session.CaptureShaderUsages(program);
        return [];
    }

    private void RequireEditableShader(ShaderDraft expectedProgram)
    {
        ArgumentNullException.ThrowIfNull(expectedProgram);
        ThrowIfClosed();
        if (_adapter.DraftType != typeof(ShaderDraft) || !CanEdit)
            throw new InvalidOperationException("This editor does not host a writable shader.");
    }

    public static void ApplyCompiledShaders(
        IReadOnlyList<(AssetEditorSession Editor, ShaderDraft ExpectedProgram, ReadOnlyMemory<byte> Bytecode)> programs,
        Action<IReadOnlyList<ShaderDraft>> beforePublish)
    {
        ArgumentNullException.ThrowIfNull(programs);
        ArgumentNullException.ThrowIfNull(beforePublish);
        if (programs.Count == 0) return;

        FastFileEditingSession session = programs[0].Editor._session;
        foreach (var (editor, expected, _) in programs)
        {
            editor.RequireEditableShader(expected);
            if (!ReferenceEquals(session, editor._session))
                throw new InvalidOperationException("All shaders must belong to the same workspace.");
        }
        session.PublishCompiledShaders(programs, beforePublish);
    }

    private TargetZoneRowIdentity WritableTarget(XAssetType type)
    {
        CheckWritable();
        if (_adapter.AssetType != type)
        {
            var asset = type switch
            {
                XAssetType.XModel => "an XModel",
                XAssetType.Font => "a Font",
                XAssetType.Material => "a Material",
                _ => "a Weapon"
            };
            throw new InvalidOperationException($"This editor does not host {asset}.");
        }
        return RowIdentity ?? throw new InvalidOperationException("An editable editor requires a stable target row.");
    }

    public bool ApplyCompiledXModel(XModelAssemblyCompileResult compiled, out IReadOnlyList<AssetValidationIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(compiled);
        var id = WritableTarget(XAssetType.XModel);
        issues = compiled.Issues;
        if (!compiled.IsSuccess) return false;

        bool result = true;
        if (compiled.IsNewGlbModel) _session.ImportGlbModel(compiled, id);
        else result = _session.PublishCompiledXModel(id, compiled.Definition, compiled.Providers);
        Validation = new(issues);
        return result;
    }

    public bool ApplyCompiledWeapon(WeaponDraft candidate, IReadOnlyList<BaseAsset> providers,
        out IReadOnlyList<AssetValidationIssue> issues) =>
        Publish(XAssetType.Weapon, candidate, providers, out issues);

    public bool ApplyCompiledFont(FontAsset definition, IReadOnlyList<BaseAsset> providers,
        out IReadOnlyList<AssetValidationIssue> issues) =>
        Publish(XAssetType.Font, definition, providers, out issues);

    public bool ApplyCompiledMaterial(MaterialDraft candidate, IReadOnlyList<BaseAsset> providers,
        out IReadOnlyList<AssetValidationIssue> issues) =>
        Publish(XAssetType.Material, candidate, providers, out issues);

    private bool Publish(XAssetType type, object candidate, IReadOnlyList<BaseAsset> providers,
        out IReadOnlyList<AssetValidationIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(candidate, type == XAssetType.Font ? "definition" : "candidate");
        ArgumentNullException.ThrowIfNull(providers);
        var id = WritableTarget(type);
        var draft = candidate is FontAsset font ? new FontDraft(font) : candidate;
        issues = Array.AsReadOnly(_adapter.Validate(draft)
            .DistinctBy(issue => (issue.FieldPath, issue.Message, issue.Severity)).ToArray());
        if (issues.Any(issue => issue.Severity == AssetValidationSeverity.Error)) return false;
        BaseAsset model = candidate switch
        {
            WeaponDraft weapon => weapon.ToAsset(),
            MaterialDraft material => material.ToAsset(),
            _ => (FontAsset)candidate
        };
        var result = _session.PublishCompiledDefinition(id, model, providers);
        Validation = new(issues);
        return result;
    }

    private const string NotSound = "This editor does not host a Sound.";
    private const string ForeignSound = "Only Sound assets owned by the current fastfile/zone can be modified.";

    // A detached payload can be edited only in its target zone. Publication
    // isolates shared payloads before replacing same-key references.
    public bool TryCaptureEditableSoundPayload(int aliasIndex, int fileIndex, out LoadedSound? payload, out string reason)
    {
        ThrowIfClosed();
        payload = null;
        if (_adapter.AssetType == XAssetType.Sound && CanEdit && RowIdentity is { } row)
            return _session.TryCaptureEditableSoundPayload(row, aliasIndex, fileIndex, out payload, out reason);
        reason = _adapter.AssetType == XAssetType.Sound ? ForeignSound : NotSound;
        return false;
    }

    public bool ApplyCompiledSound(int aliasIndex, int fileIndex, LoadedSound expectedCurrent, LoadedSound replacement,
        out IReadOnlyList<AssetValidationIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        ThrowIfClosed();
        if (_adapter.AssetType != XAssetType.Sound) throw new InvalidOperationException(NotSound);
        bool result = false;
        if (CanEdit && RowIdentity is { } row)
            result = _session.ApplyCompiledSound(row, aliasIndex, fileIndex, expectedCurrent, replacement, out issues);
        else
            issues = Array.AsReadOnly<AssetValidationIssue>([
                new($"sound.aliases[{aliasIndex}].soundFiles[{fileIndex}]", ForeignSound, AssetValidationSeverity.Error)]);
        Validation = new(issues);
        return result;
    }
}
