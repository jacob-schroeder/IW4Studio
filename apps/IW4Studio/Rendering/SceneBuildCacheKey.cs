using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Rendering;

internal readonly record struct SceneBuildCacheKey(FastFileWorkspace Workspace, long AssetPoolRevision)
{
    internal static SceneBuildCacheKey Capture(FastFileWorkspace workspace, WorkspaceZone world) =>
        new(workspace, world.LoadResult.Context.AssetPool.Revision);
}
