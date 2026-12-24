using System.Numerics;
using IW4.Studio.Desktop.Editors.XModelSurfs;
using IW4.Studio.Desktop.ViewModels;
using Xunit;

namespace IW4.Studio.Tests;

public sealed class DesktopModelEditorBehaviorTests
{
    [Fact]
    public void Exact_surface_transform_undo_redo_apply_and_revert_use_the_live_session()
    {
        using var workspace = new DesktopEditorWorkspace();
        var editor = workspace.AddGeometry();
        var view = new XModelSurfsEditorViewModel(editor);
        Assert.True(view.CanTransform);
        Vector3 original = Assert.Single(view.Scene).Position;

        view.SetExactValue(false, 0, original.X + 2);
        Assert.Equal(original.X + 2, Assert.Single(view.Scene).Position.X);
        Assert.True(view.HasUnappliedChanges);
        view.Undo();
        Assert.Equal(original, Assert.Single(view.Scene).Position);
        view.Redo();
        Assert.Equal(original.X + 2, Assert.Single(view.Scene).Position.X);

        view.ApplyChanges();
        Assert.False(view.HasUnappliedChanges);
        Assert.False(view.CanUndo);
        Assert.True(editor.HasUnsavedChanges);
        Assert.True(editor.Revert());
        Assert.False(editor.HasUnsavedChanges);
    }

    [Fact]
    public void Viewport_gesture_cancel_commit_and_undo_are_one_edit_each()
    {
        using var workspace = new DesktopEditorWorkspace();
        var editor = workspace.AddGeometry();
        var view = new XModelSurfsEditorViewModel(editor);
        XModelSurfsViewportSurface surface = Assert.Single(view.Scene);

        void Send(XModelSurfsViewportPhase phase, float x) =>
            view.HandleViewportEdit(new(0, new Vector3(x, surface.Position.Y, surface.Position.Z),
                surface.Size, phase));

        Send(XModelSurfsViewportPhase.Begin, surface.Position.X);
        Send(XModelSurfsViewportPhase.Update, surface.Position.X + 2);
        Assert.False(view.CanApply);
        Send(XModelSurfsViewportPhase.Cancel, surface.Position.X + 2);
        Assert.Equal(surface.Position, Assert.Single(view.Scene).Position);
        Assert.False(view.CanUndo);

        Send(XModelSurfsViewportPhase.Begin, surface.Position.X);
        Send(XModelSurfsViewportPhase.Update, surface.Position.X + 3);
        Send(XModelSurfsViewportPhase.Commit, surface.Position.X + 3);
        Assert.True(view.CanUndo);
        Assert.True(view.CanApply);
        view.Undo();
        Assert.Equal(surface.Position, Assert.Single(view.Scene).Position);
        Assert.True(view.CanRedo);
        view.SetExactValue(false, 0, surface.Position.X + 4);
        Assert.False(view.CanRedo);
    }

    [Fact]
    public void Surface_transform_history_keeps_the_last_forty_eight_edits()
    {
        using var workspace = new DesktopEditorWorkspace();
        var editor = workspace.AddGeometry();
        var view = new XModelSurfsEditorViewModel(editor);
        float initial = Assert.Single(view.Scene).Position.X;
        for (int i = 1; i <= 58; i++) view.SetExactValue(false, 0, initial + i);

        int undos = 0;
        while (view.CanUndo) { view.Undo(); undos++; }

        Assert.Equal(48, undos);
        Assert.Equal(initial + 10, Assert.Single(view.Scene).Position.X);
        Assert.False(view.CanUndo);
    }
}
