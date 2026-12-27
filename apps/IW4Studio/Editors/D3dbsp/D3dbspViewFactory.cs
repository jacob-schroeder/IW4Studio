using IW4.Formats.D3dbsp;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Zone;
using IW4.Runtime.Assets;
using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Editors.D3dbsp;

/// <summary>Desktop host for a synchronized multiplayer D3DBSP asset group.</summary>
public sealed class D3dbspViewFactory(
    Func<string, Task>? openInRadiant,
    Action? openInLivePreview) : IAssetEditorViewFactory
{
    // GfxMap is the primary serialized root used to register the singular
    // group editor. Name-aware routing also sends the other five group types
    // to this factory.
    public XAssetType AssetType => XAssetType.GfxMap;

    public AssetEditorViewHost Create(AssetEditorSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        AssetEditorSession editorSession = surface as AssetEditorSession
            ?? throw new InvalidDataException("D3DBSP requires an authoring session.");
        if (!D3dbspAssetTypeFacts.IsMultiplayerType(surface.Entry.AssetType) ||
            !D3dbspAssetTypeFacts.IsD3dbspName(surface.Entry.OriginalName))
        {
            throw new InvalidDataException(
                "The D3DBSP editor can host only a multiplayer .d3dbsp asset group.");
        }

        bool isTarget = surface.Entry.TargetRowIdentity is not null && !surface.Entry.IsReferencePlaceholder;
        var viewModel = new D3dbspEditorViewModel(
            editorSession,
            isTarget && openInRadiant is not null && RadiantMapLauncher.IsInstalled() ? openInRadiant : null,
            isTarget && openInLivePreview is not null && IsLoadedMap(editorSession) ? openInLivePreview : null);
        var view = new D3dbspEditorView { DataContext = viewModel };
        return new AssetEditorViewHost(view, viewModel);
    }

    private static bool IsLoadedMap(AssetEditorSession session)
    {
        // Live Preview uses the loaded zone's single world and collision map, not the editor draft.
        int worlds = 0;
        int collisionMaps = 0;
        foreach (var loaded in session.Workspace.LoadedZone.LoadedAssets)
        {
            if (loaded.Asset is GfxWorldAsset) worlds++;
            else if (loaded.Asset is ClipMapAsset) collisionMaps++;
            else continue;

            if (worlds > 1 || collisionMaps > 1 ||
                loaded.Asset.SerializedAssetName is not { } name ||
                XAssetStableIdentity.NormalizeLookupName(name) != session.Entry.NormalizedName)
                return false;
        }

        return worlds + collisionMaps > 0;
    }
}
