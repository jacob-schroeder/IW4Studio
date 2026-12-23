using IW4.Gsc.BuiltIns;
using IW4.Gsc.Workspace;
using IW4.Studio.Desktop.Gsc;

namespace IW4.Studio.Desktop.Editors.Gsc;

/// <summary>
/// Desktop-facing navigation seam for a workspace GSC source location.
/// Language services can request navigation without retaining the workbench,
/// an editor control, or a runtime asset.
/// </summary>
public interface IGscSourceNavigator
{
    Task<string?> NavigateToAsync(
        GscSourceLocation location,
        GscWorkspaceSnapshot? snapshot = null,
        CancellationToken cancellationToken = default);

    void NavigateTo(Iw4GscBuiltInDefinition builtIn);
}

public sealed class GscSourceNavigationRequestedEventArgs : EventArgs
{
    public GscSourceNavigationRequestedEventArgs(
        GscSourceLocation location,
        GscWorkspaceSnapshot snapshot)
    {
        Location = location;
        Snapshot = snapshot;
    }

    public GscSourceLocation Location { get; }

    public GscWorkspaceSnapshot Snapshot { get; }

    public string? FailureReason { get; set; }
}

public sealed class GscEngineBuiltInNavigationRequestedEventArgs : EventArgs
{
    public GscEngineBuiltInNavigationRequestedEventArgs(
        Iw4GscBuiltInDefinition builtIn) =>
        BuiltIn = builtIn ?? throw new ArgumentNullException(nameof(builtIn));

    public Iw4GscBuiltInDefinition BuiltIn { get; }
}

/// <summary>
/// Window-local broker. The composition root resolves the document identity,
/// opens its RawFile editor, and selects the requested source span.
/// </summary>
public sealed class GscSourceNavigationBroker : IGscSourceNavigator
{
    private readonly GscWorkspaceIndexService _workspace;

    public GscSourceNavigationBroker(GscWorkspaceIndexService workspace) =>
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));

    public event EventHandler<GscSourceNavigationRequestedEventArgs>?
        NavigationRequested;

    public event EventHandler<GscEngineBuiltInNavigationRequestedEventArgs>?
        EngineBuiltInNavigationRequested;

    public async Task<string?> NavigateToAsync(
        GscSourceLocation location,
        GscWorkspaceSnapshot? snapshot = null,
        CancellationToken cancellationToken = default)
    {
        if (snapshot is null)
        {
            try
            {
                snapshot = await Task.Run(
                    () => _workspace.GetSnapshot(cancellationToken),
                    cancellationToken);
            }
            catch (Exception exception) when (
                exception is ArgumentException or
                    InvalidDataException or
                    InvalidOperationException)
            {
                return exception.Message;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (NavigationRequested is null)
            return "the workbench is no longer available.";

        var request = new GscSourceNavigationRequestedEventArgs(location, snapshot);
        NavigationRequested.Invoke(this, request);
        return request.FailureReason;
    }

    public void NavigateTo(Iw4GscBuiltInDefinition builtIn) =>
        EngineBuiltInNavigationRequested?.Invoke(
            this,
            new GscEngineBuiltInNavigationRequestedEventArgs(builtIn));
}
