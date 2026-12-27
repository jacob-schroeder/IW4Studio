using IW4.Game.Zone;
using IW4.Studio.Desktop.Editors.D3dbsp;
using IW4.Studio.Desktop.ViewModels;
using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Editors.AddonMapEnts;

internal sealed class AddonMapEntsViewFactory(
    FastFileWorkspace? workspace,
    Func<string, Task>? openInRadiant,
    Func<WorkspaceAssetCatalogEntry, Action?>? getPreviewAction) : IAssetEditorViewFactory
{
    public XAssetType AssetType => XAssetType.AddonMapEnts;

    public AssetEditorViewHost Create(AssetEditorSurface surface)
    {
        if (surface is not AssetEditorSession session)
            throw new InvalidDataException("The mission scene editor needs a loaded definition.");
        var editor = new AddonMapEntsEditorViewModel(session);
        Func<Task>? recover = session.Entry.TargetRowIdentity is not null && session.CanEdit &&
            !session.Entry.IsReferencePlaceholder &&
            session.Entry.OriginalName is { } name &&
            name.StartsWith("maps/so_", StringComparison.OrdinalIgnoreCase) &&
            name.EndsWith(".mapents", StringComparison.OrdinalIgnoreCase) &&
            name.AsSpan(5).IndexOf('/') < 0 &&
            openInRadiant is { } open && RadiantMapLauncher.IsInstalled()
                ? () => open(name)
                : null;
        Action? preview = getPreviewAction?.Invoke(session.Entry);
        return new(new AddonMapEntsEditorView(editor, workspace, recover, preview), editor, false);
    }
}
