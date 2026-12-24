using IW4.Game.Zone;
using IW4.Studio.Desktop.Workbench.Composition;
using IW4.Studio.Desktop.Workbench.Selection;
using IW4.Studio.Documents;
using Xunit;

namespace IW4.Studio.Tests;

public sealed class WorkbenchEditorTabBehaviorTests
{
    [Fact]
    public void Tab_updates_selection_metadata_and_notifies_bound_properties()
    {
        using var workspace = new DesktopEditorWorkspace();
        WorkspaceAssetCatalogEntry entry = workspace.Add(XAssetType.LeaderboardDef, "test/board");
        var identity = WorkbenchAssetSelectionIdentity.ForTargetRow(
            Assert.IsType<TargetZoneRowIdentity>(entry.TargetRowIdentity));
        var initial = new WorkbenchAssetSelection(identity, XAssetType.LeaderboardDef,
            "Initial board", "test/board", WorkspaceAssetAccess.Editable,
            "workspace", null, true);
        using var tab = new WorkbenchEditorTabViewModel(
            WorkbenchEditorTabKey.Create(initial, null), initial, null, null, null, null, null, null);
        var changed = new List<string?>();
        tab.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        Assert.Equal("Initial board", tab.Title);
        Assert.Equal("EDITABLE", tab.AccessBadge);
        var updated = new WorkbenchAssetSelection(identity, XAssetType.LeaderboardDef,
            "Updated board", "test/board", WorkspaceAssetAccess.ReadOnly,
            "dependency", "test_zone", true);
        tab.UpdateSelection(updated, null, null);

        Assert.Equal("Updated board", tab.Title);
        Assert.Equal("READ ONLY", tab.AccessBadge);
        Assert.Equal("test_zone", tab.ProviderZone);
        Assert.Contains("Title", changed);
        Assert.Contains("AccessBadge", changed);
        Assert.Contains("ToolTipText", changed);
        Assert.Contains("Updated board", tab.ToolTipText);
    }
}
