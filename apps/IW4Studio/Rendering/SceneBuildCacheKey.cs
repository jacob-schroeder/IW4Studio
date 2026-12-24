using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Rendering;

internal readonly record struct SceneBuildCacheKey(FastFileWorkspace Workspace, long AssetPoolRevision)
{
    internal static SceneBuildCacheKey Capture(FastFileWorkspace workspace) =>
        new(workspace, workspace.LoadedZone.Context.AssetPool.Revision);
}
