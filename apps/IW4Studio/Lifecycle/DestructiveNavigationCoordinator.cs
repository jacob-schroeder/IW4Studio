using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Lifecycle;

/// <summary>
/// A destructive transition requested while an editing workspace is active.
/// The action names are deliberately independent of any particular Avalonia
/// event so menu, chrome, and application-lifetime routes share one policy.
/// </summary>
public enum DestructiveNavigationAction
{
    OpenAnother,
    CloseEditorTab,
    CloseEditorTabs,
    CloseScriptStrings,
    Exit,
    WindowClose,
    ApplicationShutdown
}

/// <summary>
/// Choices presented for one destructive action. Save is offered only when a
/// whole-document Save As capability check succeeded.
/// </summary>
public enum UnsavedChangesDecision
{
    Cancel = 0,
    DiscardChanges = 1,
    Save = 2
}

/// <summary>Ownership boundary for the changes described by a prompt.</summary>
public enum UnsavedChangesScope
{
    Workspace,
    EditorInput
}

/// <summary>
/// The observable result of a destructive-navigation request.
/// </summary>
public enum DestructiveNavigationResult
{
    Proceeded,
    Cancelled,
    Coalesced,
    Failed
}

/// <summary>
/// Application-level save outcome used by destructive-navigation policy.
/// This keeps the lifecycle boundary independent of the concrete fastfile or
/// compiled-map Save As pipeline that handled the request.
/// </summary>
public enum WorkspaceSaveStatus
{
    Succeeded,
    Cancelled,
    Failed
}

/// <summary>
/// Immutable prompt data for either workspace changes or transient editor
/// input. It deliberately contains no runtime asset or mutable draft data.
/// </summary>
public sealed record UnsavedChangesPrompt(
    DestructiveNavigationAction Action,
    string FastFilePath,
    int ChangedItemCount,
    bool CanSave,
    UnsavedChangesScope Scope)
{
    public string FastFileName => Path.GetFileName(FastFilePath);
}

/// <summary>
/// UI boundary for the unsaved-change decision.
/// </summary>
public interface IUnsavedChangesDialog
{
    Task<UnsavedChangesDecision> ShowAsync(UnsavedChangesPrompt prompt);
}

/// <summary>
/// Serializes destructive workspace transitions. A single active request owns
/// the prompt and transition; overlapping requests are coalesced, so they
/// neither display a second dialog nor execute a second disposal/replacement.
/// </summary>
public sealed class DestructiveNavigationCoordinator
{
    private int _navigationInProgress;

    public async Task<DestructiveNavigationResult> NavigateAsync(
        FastFileEditingSession session,
        DestructiveNavigationAction action,
        IUnsavedChangesDialog dialog,
        Func<Task> proceedAsync,
        Func<int> countStagedInputs,
        Func<Task<WorkspaceSaveStatus>>? saveAsync = null,
        Func<int>? countAdditionalChanges = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(dialog);
        ArgumentNullException.ThrowIfNull(proceedAsync);
        ArgumentNullException.ThrowIfNull(countStagedInputs);
        if (!Enum.IsDefined(action))
            throw new ArgumentOutOfRangeException(nameof(action));

        if (Interlocked.CompareExchange(ref _navigationInProgress, 1, 0) != 0)
            return DestructiveNavigationResult.Coalesced;

        try
        {
            int stagedCount = countStagedInputs();
            ArgumentOutOfRangeException.ThrowIfNegative(stagedCount);
            if (stagedCount > 0)
            {
                var prompt = new UnsavedChangesPrompt(
                    action, session.Workspace.Document.Request.Path, stagedCount,
                    CanSave: false, UnsavedChangesScope.EditorInput);
                if (await dialog.ShowAsync(prompt) != UnsavedChangesDecision.DiscardChanges)
                    return DestructiveNavigationResult.Cancelled;
            }

            // Closing tabs leaves applied drafts in the workspace.
            bool closingTabs = action is DestructiveNavigationAction.CloseEditorTab
                or DestructiveNavigationAction.CloseEditorTabs;
            int changedCount = closingTabs ? 0 : CountWorkspaceChanges(session, countAdditionalChanges);
            if (changedCount > 0)
            {
                var prompt = new UnsavedChangesPrompt(
                    action, session.Workspace.Document.Request.Path, changedCount,
                    CanSave: saveAsync is not null, UnsavedChangesScope.Workspace);
                switch (await dialog.ShowAsync(prompt))
                {
                    case UnsavedChangesDecision.DiscardChanges:
                        break;
                    case UnsavedChangesDecision.Save when saveAsync is not null:
                        WorkspaceSaveStatus save = await saveAsync();
                        if (save == WorkspaceSaveStatus.Cancelled)
                            return DestructiveNavigationResult.Cancelled;
                        if (save != WorkspaceSaveStatus.Succeeded ||
                            CountWorkspaceChanges(session, countAdditionalChanges) != 0)
                            return DestructiveNavigationResult.Failed;
                        break;
                    default:
                        return DestructiveNavigationResult.Cancelled;
                }
            }

            await proceedAsync();
            return DestructiveNavigationResult.Proceeded;
        }
        catch (OperationCanceledException)
        {
            return DestructiveNavigationResult.Cancelled;
        }
        catch
        {
            // If the prompt or transition fails, keep the workspace open.
            return DestructiveNavigationResult.Failed;
        }
        finally
        {
            Volatile.Write(ref _navigationInProgress, 0);
        }
    }

    private static int CountWorkspaceChanges(
        FastFileEditingSession session,
        Func<int>? countAdditionalChanges)
    {
        AssetChangeSet changes = session.ChangeSet;
        int pending = session.PendingDocumentChangeCount;
        int additional = countAdditionalChanges?.Invoke() ?? 0;
        ArgumentOutOfRangeException.ThrowIfNegative(pending);
        ArgumentOutOfRangeException.ThrowIfNegative(additional);
        return checked(changes.ChangedRowCount + changes.ChangedProviderCount + pending + additional);
    }
}
