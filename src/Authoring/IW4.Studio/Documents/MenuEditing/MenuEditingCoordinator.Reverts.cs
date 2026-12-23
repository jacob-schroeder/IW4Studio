using IW4.Game.Assets.Menu;

namespace IW4.Studio.Documents.MenuEditing;

public sealed partial class MenuEditingCoordinator
{
    public MenuAuthorityEditResult RevertTopLevelMenu(
        TargetZoneRowIdentity rowIdentity,
        MenuAuthorityResolutionSnapshot expectedResolution)
    {
        ThrowIfDisposed();
        RequireCurrent(expectedResolution);
        string name = RequireMenu(rowIdentity).Current.Window.Name ??
            throw new InvalidDataException("The top-level Menu has no name.");
        MenuAuthorityResolutionSnapshot current = ResolveMenu(name);
        RequireExpectedTopLevelAuthority(rowIdentity, expectedResolution, current);
        MenuAuthorityOwnerSnapshot owner = current.Owner ??
            throw new InvalidOperationException(
                "The selected top-level Menu does not own the resolved authority.");

        RequireIndependentRevert(current);
        return RevertTopLevelOwner(owner, expectedResolution);
    }

    public bool CanRevertMenuFile(TargetZoneRowIdentity rowIdentity)
    {
        ThrowIfDisposed();
        RequireMenuFile(rowIdentity);
        var candidate = (MenuFileAsset)_session.CaptureSavedDefinition(rowIdentity);
        return FindMenuFileRevertConflict(rowIdentity, candidate) is null;
    }

    public MenuFileRevertResult RevertMenuFile(TargetZoneRowIdentity rowIdentity)
    {
        ThrowIfDisposed();
        MenuFileRow row = RequireMenuFile(rowIdentity);
        var candidate = (MenuFileAsset)_session.CaptureSavedDefinition(rowIdentity);
        if (FindMenuFileRevertConflict(rowIdentity, candidate) is { } conflict)
        {
            throw new InvalidOperationException(
                $"MenuFile row {rowIdentity.SerializedIndex} cannot be reverted " +
                $"because saved Menu '{conflict.Name}' differs from the current " +
                $"complete definition in target row " +
                $"{conflict.RowIdentity.SerializedIndex}.");
        }

        MenuFileDocumentIdentity candidateIdentity = MenuFileDocumentIdentity.Create(candidate);
        if (!PublishMenuFileRowChange(rowIdentity, row, candidate, candidateIdentity))
        {
            MenuFileEditorSnapshot current = MenuAssetProjector.Project(
                row.Current,
                row.Identity);
            return new MenuFileRevertResult(false, current);
        }
        MenuFileEditorSnapshot snapshot = MenuAssetProjector.Project(
            candidate,
            candidateIdentity);
        RaiseChanged(
            MenuEditingCoordinatorChangeKind.MenuFileReverted,
            rowIdentity,
            normalizedMenuName: null,
            resolution: null);
        return new MenuFileRevertResult(true, snapshot);
    }

    private MenuAuthorityEditResult RevertTopLevelOwner(
        MenuAuthorityOwnerSnapshot owner,
        MenuAuthorityResolutionSnapshot expectedResolution)
    {
        MenuRow row = RequireMenu(owner.RowIdentity);
        MenuDefAsset candidate = (MenuDefAsset)_session.CaptureSavedDefinition(
            owner.RowIdentity);

        if (!_session.PublishAppliedDefinition(owner.RowIdentity, candidate))
            return new MenuAuthorityEditResult(false, expectedResolution);
        row.Current = candidate;
        row.Identity = MenuDocumentIdentity.Create(candidate);
        AdvanceAuthorityRevision();
        return CompleteMenuRevert(owner, expectedResolution);
    }

    private MenuAuthorityEditResult CompleteMenuRevert(
        MenuAuthorityOwnerSnapshot owner,
        MenuAuthorityResolutionSnapshot expectedResolution)
    {
        MenuAuthorityResolutionSnapshot resolution = ResolveMenu(
            expectedResolution.RequestedName);
        RaiseChanged(
            MenuEditingCoordinatorChangeKind.MenuReverted,
            owner.RowIdentity,
            expectedResolution.NormalizedName,
            resolution);
        return new MenuAuthorityEditResult(true, resolution);
    }

    private static void RequireIndependentRevert(
        MenuAuthorityResolutionSnapshot resolution)
    {
        int definitions = resolution.Occurrences.Count(occurrence =>
            occurrence.MaterializesDefinition);
        if (definitions != 1)
        {
            throw new InvalidOperationException(
                $"Menu '{resolution.RequestedName}' has {definitions} complete " +
                "target definitions, so a row-only revert would split its " +
                "synchronized authority.");
        }
    }

    private (string Name, TargetZoneRowIdentity RowIdentity)? FindMenuFileRevertConflict(
        TargetZoneRowIdentity rowIdentity, MenuFileAsset candidate)
    {
        foreach (MenuDefReference registration in candidate.Menus)
        {
            if (!registration.Pointer.ConsumesSource)
                continue;
            MenuDefAsset savedMenu = registration.CanonicalMenu ??
                throw new InvalidDataException(
                    "A materialized saved MenuFile registration has no canonical definition.");
            string name = savedMenu.Window.Name ??
                throw new InvalidDataException("A saved inline Menu has no name.");
            if (FindExternalConflict(name, savedMenu, rowIdentity) is { } conflict)
                return (name, conflict.RowIdentity);
        }

        return null;
    }
}
