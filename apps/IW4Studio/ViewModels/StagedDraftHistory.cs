using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.ViewModels;

internal sealed class StagedDraftHistory<TDraft, TSelection> where TDraft : class
{
    private readonly AssetEditorSession _session;
    private readonly Func<TDraft, TDraft> _clone;
    private readonly Func<TDraft, TDraft, bool> _matches;
    private readonly List<(TDraft Draft, TSelection Selection)> _undo = [];
    private TDraft _baseline;

    internal StagedDraftHistory(
        AssetEditorSession session, Func<TDraft, TDraft> clone, Func<TDraft, TDraft, bool> matches)
    {
        _session = session;
        _clone = clone;
        _matches = matches;
        _baseline = session.OpenDraft<TDraft>();
        Working = _clone(_baseline);
    }

    internal TDraft Working { get; private set; }
    internal bool HasChanges => !_matches(Working, _baseline);
    internal bool CanUndo => _undo.Count > 0;

    internal void Record(TDraft candidate, TSelection selection)
    {
        _undo.Add((Working, selection));
        if (_undo.Count > 32) _undo.RemoveAt(0);
        Working = candidate;
    }

    internal TSelection Undo()
    {
        var previous = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        Working = previous.Draft;
        return previous.Selection;
    }

    private void Load(TDraft current)
    {
        _baseline = current;
        Working = _clone(current);
        _undo.Clear();
    }

    internal void Apply(Action<TDraft, TDraft, TDraft> merge)
    {
        var current = _session.ApplyAndRead<TDraft>(draft => merge(draft, _baseline, Working));
        Load(current);
    }

    internal bool Refresh()
    {
        if (HasChanges) return false;
        var current = _session.OpenDraft<TDraft>();
        if (_matches(_baseline, current)) return false;
        Load(current);
        return true;
    }
}
