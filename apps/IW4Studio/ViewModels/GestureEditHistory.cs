namespace IW4.Studio.Desktop.ViewModels;

internal sealed class GestureEditHistory<TState>(int limit) where TState : class
{
    private readonly List<TState> _undo = [], _redo = [];

    internal TState? Gesture { get; set; }
    internal bool CanUndo => Gesture is null && _undo.Count > 0;
    internal bool CanRedo => Gesture is null && _redo.Count > 0;

    internal void Record(TState previous)
    {
        _undo.Add(previous);
        if (_undo.Count > limit) _undo.RemoveAt(0);
        _redo.Clear();
    }

    internal TState Undo(TState current) => Restore(_undo, _redo, current);
    internal TState Redo(TState current) => Restore(_redo, _undo, current);

    private static TState Restore(List<TState> from, List<TState> to, TState current)
    {
        to.Add(current);
        var previous = from[^1];
        from.RemoveAt(from.Count - 1);
        return previous;
    }

    internal void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }
}
