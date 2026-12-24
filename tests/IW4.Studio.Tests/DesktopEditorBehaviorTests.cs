using System.Numerics;
using IW4.Game.Assets.Sound;
using IW4.Game.Zone;
using IW4.Studio.Desktop.Editors.SndCurve;
using IW4.Studio.Desktop.ViewModels;
using Xunit;

namespace IW4.Studio.Tests;

public sealed class DesktopEditorBehaviorTests
{
    [Fact]
    public void Leaderboard_staged_edits_refresh_only_when_clean_and_reject_stale_apply()
    {
        using var workspace = new DesktopEditorWorkspace();
        var editor = workspace.AddAndOpen(XAssetType.LeaderboardDef, "test/board");
        var first = new LeaderboardEditorViewModel(editor);
        var second = new LeaderboardEditorViewModel(editor);

        first.AddColumn();
        Assert.True(first.HasUnappliedChanges);
        Assert.Single(first.Columns);
        first.Apply();
        Assert.False(first.HasUnappliedChanges);
        Assert.True(editor.HasUnsavedChanges);

        second.RefreshWorkspace();
        Assert.Single(second.Columns);
        second.SetBoardId(11);
        first.SetBoardId(22);
        first.Apply();
        second.RefreshWorkspace();
        Assert.Equal(11, second.BoardId);
        Assert.True(second.HasUnappliedChanges);

        second.Apply();
        Assert.Equal(22, editor.OpenDraft<IW4.Studio.Documents.LeaderboardDraft>().BoardId);
        Assert.Equal(11, second.BoardId);
        Assert.Contains("changed since", second.Status);
    }

    [Fact]
    public void Leaderboard_undo_retains_the_last_thirty_two_staged_edits()
    {
        using var workspace = new DesktopEditorWorkspace();
        var editor = workspace.AddAndOpen(XAssetType.LeaderboardDef, "test/board");
        var view = new LeaderboardEditorViewModel(editor);
        for (int id = 1; id <= 40; id++) view.SetBoardId(id);

        int undos = 0;
        while (view.CanUndo)
        {
            view.Undo();
            undos++;
        }

        Assert.Equal(32, undos);
        Assert.Equal(8, view.BoardId);
        Assert.True(view.HasUnappliedChanges);
        Assert.False(editor.HasUnsavedChanges);
    }

    [Fact]
    public void Impact_effect_apply_undo_and_workspace_revert_follow_the_live_session()
    {
        using var workspace = new DesktopEditorWorkspace();
        workspace.Add(XAssetType.Fx, "test/effect");
        var editor = workspace.AddAndOpen(XAssetType.ImpactFx, "test/impact");
        var view = new ImpactFxEditorViewModel(editor);

        view.Assign("test/effect");
        Assert.True(view.IsAssigned(view.Slot));
        Assert.True(view.HasUnappliedChanges);
        view.Apply();
        Assert.False(view.HasUnappliedChanges);
        Assert.True(editor.HasUnsavedChanges);

        view.Clear();
        Assert.False(view.IsAssigned(view.Slot));
        view.Undo();
        Assert.True(view.IsAssigned(view.Slot));
        Assert.False(view.HasUnappliedChanges);

        Assert.True(editor.Revert());
        view.RefreshWorkspace();
        Assert.False(view.IsAssigned(view.Slot));
        Assert.False(editor.HasUnsavedChanges);
    }

    [Fact]
    public void Map_entity_cancel_undo_apply_and_revert_update_the_scene()
    {
        using var workspace = new DesktopEditorWorkspace();
        var editor = workspace.AddAndOpen(XAssetType.AddonMapEnts, "test/mission");
        var view = new AddonMapEntsEditorViewModel(editor);

        view.StartPlace("marker");
        Assert.NotNull(view.Ghost);
        view.Cancel();
        Assert.Null(view.Ghost);
        Assert.Empty(view.Objects);

        view.StartPlace("marker");
        view.Place(new Vector3(1, 2, 3));
        Assert.Single(view.Objects);
        Assert.True(view.HasUnappliedChanges);
        view.Undo();
        Assert.Empty(view.Objects);
        Assert.False(view.HasUnappliedChanges);

        view.StartPlace("marker");
        view.Place(new Vector3(1, 2, 3));
        view.Apply();
        Assert.False(view.HasUnappliedChanges);
        Assert.True(editor.HasUnsavedChanges);
        Assert.True(editor.Revert());
        view.RefreshWorkspace();
        Assert.Empty(view.Objects);
    }

    [Fact]
    public void Sound_curve_gesture_cancel_commit_and_branch_update_history()
    {
        using var workspace = new DesktopEditorWorkspace();
        var editor = workspace.AddAndOpen(XAssetType.SndCurve, "test/curve");
        var view = new SndCurveEditorViewModel(editor);
        view.AddPoint();
        view.Apply();
        int index = view.SelectedIndex;
        SndCurveKnot original = view.Points[index];

        view.HandleGraphEdit(new(index, original, SndCurveGraphEditPhase.Begin));
        view.HandleGraphEdit(new(index, new(.5f, .2f), SndCurveGraphEditPhase.Update));
        Assert.False(view.CanApply);
        view.HandleGraphEdit(new(index, new(.5f, .2f), SndCurveGraphEditPhase.Cancel));
        Assert.Equal(original, view.Points[index]);
        Assert.False(view.CanUndo);

        view.HandleGraphEdit(new(index, original, SndCurveGraphEditPhase.Begin));
        view.HandleGraphEdit(new(index, new(.5f, .2f), SndCurveGraphEditPhase.Update));
        view.HandleGraphEdit(new(index, new(.5f, .2f), SndCurveGraphEditPhase.Commit));
        Assert.True(view.CanUndo);
        Assert.True(view.CanApply);
        view.Undo();
        Assert.Equal(original, view.Points[index]);
        Assert.True(view.CanRedo);
        view.SetPoint(.5f, .3f);
        Assert.False(view.CanRedo);
        view.Apply();
        Assert.False(view.HasUnappliedChanges);
        Assert.True(editor.HasUnsavedChanges);
    }

    [Fact]
    public void Sound_curve_undo_and_redo_are_bounded_to_sixty_four_edits()
    {
        using var workspace = new DesktopEditorWorkspace();
        var editor = workspace.AddAndOpen(XAssetType.SndCurve, "test/curve");
        var view = new SndCurveEditorViewModel(editor);
        view.AddPoint();
        view.Apply();
        for (int i = 0; i < 74; i++) view.SetPoint(.5f, i % 2 == 0 ? .2f : .8f);

        int undos = 0;
        while (view.CanUndo) { view.Undo(); undos++; }
        int redos = 0;
        while (view.CanRedo) { view.Redo(); redos++; }

        Assert.Equal(64, undos);
        Assert.Equal(64, redos);
    }
}
