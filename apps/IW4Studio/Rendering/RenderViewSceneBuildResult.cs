using System.Diagnostics.CodeAnalysis;
using IW4.Render;

namespace IW4.Studio.Desktop.Rendering;

internal sealed class RenderViewSceneBuildResult
{
    internal RenderViewSceneBuildResult(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        NonRenderableReason = reason;
    }

    internal RenderViewSceneBuildResult(MapRenderScene scene, RenderCamera initialCamera,
        IReadOnlyList<RenderCamera> playerStarts)
    {
        Scene = scene ?? throw new ArgumentNullException(nameof(scene));
        InitialCamera = initialCamera;
        PlayerStarts = playerStarts;
    }

    [MemberNotNullWhen(true, nameof(Scene))]
    internal bool IsRenderable => Scene is not null;

    internal MapRenderScene? Scene { get; }
    internal RenderCamera InitialCamera { get; }
    internal IReadOnlyList<RenderCamera> PlayerStarts { get; } = [];
    internal string? NonRenderableReason { get; }

    internal bool MatchesTextureRevision(long revision) =>
        Scene is not { WorldTextureRevisionAtConstruction: >= 0 } scene ||
        scene.WorldTextureRevisionAtConstruction == revision;
}
