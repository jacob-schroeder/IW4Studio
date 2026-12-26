using IW4.Render.Collision;

namespace IW4.Render.EditorPreview;

// A map's placements share immutable definitions. Keep motion history with
// the active viewport, and drop particles that left its sampling window.
internal sealed class FxSimulation(MapCollisionWorld? world)
{
    private Dictionary<FxParticleMotion, FxParticlePath> _previous = [];
    private Dictionary<FxParticleMotion, FxParticlePath> _active = [];

    internal Dictionary<string, FxDrawBatch>? ViewModelBatches { get; init; }
    internal List<FxSceneLight> Lights { get; } = [];
    internal MapCollisionWorld? World => world;

    internal void BeginFrame()
    {
        (_previous, _active) = (_active, _previous);
        _active.Clear();
        Lights.Clear();
    }

    internal FxParticlePath Path(in FxParticleMotion motion)
    {
        if (_active.TryGetValue(motion, out var current)) return current;
        if (!_previous.TryGetValue(motion, out var path))
            path = new FxParticlePath();
        _active.Add(motion, path);
        return path;
    }
}
