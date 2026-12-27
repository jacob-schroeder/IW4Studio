using IW4.Formats.D3dbsp;
using IW4.Game.Zone;
using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Editors.D3dbsp;

/// <summary>Desktop host for multiplayer D3DBSP groups and single-player map recovery.</summary>
public sealed class D3dbspViewFactory(
    Func<string, Task>? openInRadiant,
    Func<WorkspaceAssetCatalogEntry, Action?> getPreviewAction,
    Func<string?, bool> isSinglePlayerMap) : IAssetEditorViewFactory
{
    // Name-aware routing sends the other members of a map group here too.
    public XAssetType AssetType => XAssetType.GfxMap;

    public AssetEditorViewHost Create(AssetEditorSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        string? assetName = surface.Entry.OriginalName;
        bool isSinglePlayer = D3dbspAssetTypeFacts.IsMapGroupType(surface.Entry.AssetType) &&
            isSinglePlayerMap(assetName);
        if (!isSinglePlayer &&
            (!D3dbspAssetTypeFacts.IsMultiplayerType(surface.Entry.AssetType) ||
             !D3dbspAssetTypeFacts.IsD3dbspName(assetName)))
        {
            throw new InvalidDataException(
                "The map editor requires a D3DBSP asset group or a single-player map.");
        }

        AssetEditorSession? editorSession = surface as AssetEditorSession;
        bool isTarget = surface.Entry.TargetRowIdentity is not null && !surface.Entry.IsReferencePlaceholder;
        bool canRecover = isTarget && (!isSinglePlayer || surface.Entry.Access == WorkspaceAssetAccess.Editable);
        Func<string, Task>? radiant = canRecover && openInRadiant is not null &&
            RadiantMapLauncher.IsInstalled() ? openInRadiant : null;
        Action? preview = getPreviewAction(surface.Entry);
        var viewModel = isSinglePlayer
            ? new D3dbspEditorViewModel(surface, radiant, preview)
            : new D3dbspEditorViewModel(
                editorSession ?? throw new InvalidDataException("D3DBSP requires an authoring session."),
                radiant,
                preview);
        var view = new D3dbspEditorView { DataContext = viewModel };
        return new AssetEditorViewHost(view, viewModel);
    }
}
