using System.Numerics;
using IW4.Radiant.Desktop.MapSource;

namespace IW4.Radiant.Desktop.Editing;

internal sealed class SelectionTransformDrag
{
    private MapDocument? _document;
    internal Matrix4x4 Applied { get; private set; } = Matrix4x4.Identity;
    internal bool IsEditing => _document is not null;

    // Both viewports measure from pointer-down. Apply only the difference from the
    // last snapped target, and take one undo snapshot on the first actual change.
    internal bool Apply(EditorSession session, Matrix4x4 target)
    {
        if (target == Applied) return false;
        if (!Matrix4x4.Invert(Applied, out Matrix4x4 inverse))
            throw new ArgumentException("The previous transform cannot be inverted.");
        if (!IsEditing)
        {
            session.BeginEdit();
            session.BeginTransformPreview();
            _document = session.Document;
        }
        Matrix4x4 delta = inverse * target;
        SelectionTransforms.Apply(session, delta);
        Applied = target;
        session.RefreshTransformPreview(delta);
        return true;
    }

    internal void Complete(EditorSession session, bool cancel)
    {
        if (_document is null) return;
        bool ownsDocument = ReferenceEquals(_document, session.Document);
        bool changed = Applied != Matrix4x4.Identity;
        _document = null;
        Applied = Matrix4x4.Identity;
        session.EndTransformPreview();
        if (!ownsDocument) return;
        if (cancel) session.CancelEdit();
        else session.CompleteEdit(changed);
    }
}
