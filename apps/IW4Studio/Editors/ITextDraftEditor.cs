namespace IW4.Studio.Desktop.Editors;

internal interface ITextDraftEditor : IAssetEditorStagingState
{
    bool IsEditable { get; }
    void RevertDraft();
    void ApplyChanges();
}
