using IW4.Render.Collision;

namespace IW4.Render.EditorPreview;

// A map's placements share immutable definitions. Keep motion history with
// the active viewport, and drop particles that left its sampling window.
internal sealed class FxSimulation(MapCollisionWorld? world)
{
    private readonly FxFrameCache<FxParticlePath> _paths = new();
    internal FxFrameCache<FxPreviewVertex[]> Marks { get; } = new();

    internal Dictionary<string, FxDrawBatch>? ViewModelBatches { get; init; }
    internal List<FxSceneLight> Lights { get; } = [];
    internal MapCollisionWorld? World => world;

    internal void BeginFrame()
    {
        _paths.BeginFrame();
        Marks.BeginFrame();
        Lights.Clear();
    }

    internal FxParticlePath Path(in FxParticleMotion motion)
    {
        if (_paths.TryGetValue(motion, out var path)) return path;
        path = new FxParticlePath();
        _paths.Add(motion, path);
        return path;
    }
}
