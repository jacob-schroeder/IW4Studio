using System.Diagnostics.CodeAnalysis;

namespace IW4.Render.EditorPreview;

internal sealed class FxFrameCache<T> where T : class
{
    private Dictionary<FxParticleMotion, T> _previous = [];
    private Dictionary<FxParticleMotion, T> _active = [];

    internal void BeginFrame()
    {
        (_previous, _active) = (_active, _previous);
        _active.Clear();
    }

    internal bool TryGetValue(in FxParticleMotion motion, [NotNullWhen(true)] out T? value)
    {
        if (_active.TryGetValue(motion, out value)) return true;
        if (!_previous.TryGetValue(motion, out value)) return false;
        _active.Add(motion, value);
        return true;
    }

    internal void Add(in FxParticleMotion motion, T value) => _active.Add(motion, value);
}
