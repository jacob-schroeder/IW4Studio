using IW4.Game.Zone;
using IW4.Studio.Desktop.Editors;
using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.ViewModels;

/// <summary>
/// Desktop façade over one Localize editor session. The localized value is
/// staged in the text buffer until Apply; the key remains locked because it
/// is the serialized row identity.
/// </summary>
public sealed class LocalizeEditorViewModel
    : ObservableObject,
      IAssetEditorProperties,
      IAssetEditorDiagnostics,
      ITextDraftEditor
{
    private readonly AssetEditorSession _editorSession;
    private LocalizeDraft? _draft;
    private readonly LocalizeReadOnlySnapshot? _readOnlySnapshot;
    private string _valueInput = string.Empty;
    private IReadOnlyList<AssetValidationIssue> _diagnostics = [];

    public LocalizeEditorViewModel(AssetEditorSession editorSession)
    {
        _editorSession = editorSession
            ?? throw new ArgumentNullException(nameof(editorSession));
        if (editorSession.Entry.AssetType != XAssetType.Localize)
        {
            throw new InvalidDataException(
                "The Localize view model can host only Localize editor sessions.");
        }

        switch (editorSession.Mode)
        {
            case WorkspaceAssetAccess.Editable:
                _draft = editorSession.OpenDraft<LocalizeDraft>();
                _valueInput = DisplayValue(_draft.Value);
                _diagnostics = editorSession.Validation.Issues;
                break;

            case WorkspaceAssetAccess.ReadOnly:
                try
                {
                    _readOnlySnapshot =
                        LocalizeReadOnlySnapshot.CaptureResolvedProvider(
                            editorSession);
                    _valueInput = DisplayValue(_readOnlySnapshot.Value);
                }
                catch (InvalidDataException exception)
                {
                    _diagnostics =
                    [
                        new AssetValidationIssue(
                            "provider",
                            exception.Message,
                            AssetValidationSeverity.Error)
                    ];
                }
                break;

            case WorkspaceAssetAccess.ContentUnavailable:
                break;

            default:
                throw new InvalidDataException(
                    $"Unknown Localize editor mode '{editorSession.Mode}'.");
        }
    }

    public bool IsEditable => _editorSession.CanEdit;
    public bool HasUnappliedChanges =>
        IsEditable &&
        _draft is not null &&
        !string.Equals(
            ValueInput,
            DisplayValue(_draft.Value),
            StringComparison.Ordinal);

    public string OriginalName =>
        _draft?.Name
        ?? _readOnlySnapshot?.Name
        ?? _editorSession.Entry.OriginalName
        ?? string.Empty;

    public string ValueInput
    {
        get => _valueInput;
        set
        {
            value ??= string.Empty;
            if (!SetProperty(ref _valueInput, value))
                return;

            if (IsEditable)
                Diagnostics = _editorSession.Validation.Issues;
            NotifyValueChanged();
        }
    }

    public IReadOnlyList<AssetValidationIssue> Diagnostics
    {
        get => _diagnostics;
        private set => SetProperty(ref _diagnostics, value);
    }

    public string PropertySectionName => "Localize";

    public IReadOnlyList<AssetEditorProperty> EditorProperties =>
    [
        new("Characters", ValueInput.Length.ToString("N0")),
        new(
            "Applied storage",
            CurrentStoredValue() is null ? "NULL" : "String"),
        new("Key", "Locked row identity")
    ];

    public void ApplyChanges()
    {
        if (!HasUnappliedChanges)
            return;

        string value = ValueInput;
        try
        {
            UpdateDraft(_editorSession.ApplyAndRead<LocalizeDraft>(draft => draft.SetValue(value)));
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException or OverflowException)
        {
            Diagnostics =
            [
                .. _editorSession.Validation.Issues,
                new AssetValidationIssue("value", exception.Message, AssetValidationSeverity.Error)
            ];
        }
    }

    public void RevertDraft()
    {
        if (!IsEditable)
            return;

        _editorSession.Revert();
        UpdateDraft(_editorSession.OpenDraft<LocalizeDraft>());
    }

    private void UpdateDraft(LocalizeDraft draft)
    {
        _draft = draft;
        Diagnostics = _editorSession.Validation.Issues;
        SetProperty(ref _valueInput, DisplayValue(draft.Value), nameof(ValueInput));
        NotifyValueChanged();
    }

    private void NotifyValueChanged()
    {
        OnPropertyChanged(nameof(HasUnappliedChanges));
        OnPropertyChanged(nameof(EditorProperties));
    }

    private string? CurrentStoredValue() => _draft is not null
        ? _draft.Value
        : _readOnlySnapshot?.Value;

    private static string DisplayValue(string? value) => value ?? string.Empty;
}
