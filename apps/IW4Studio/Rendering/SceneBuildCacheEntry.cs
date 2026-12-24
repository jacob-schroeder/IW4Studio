namespace IW4.Studio.Desktop.Rendering;

internal sealed class SceneBuildCacheEntry
{
    private readonly Lock _progressLock = new();
    private readonly List<Action<string>> _progressObservers = [];
    private string? _latestProgress;

    internal SceneBuildCacheEntry(
        Func<Action<string>, RenderViewSceneBuildResult> build,
        CancellationToken buildCancellationToken)
    {
        BuildTask = Task.Run(() => build(ReportProgress), buildCancellationToken);
    }

    internal Task<RenderViewSceneBuildResult> BuildTask { get; }

    internal bool CanServe(long textureRevision) =>
        !BuildTask.IsCompleted ||
        (BuildTask.IsCompletedSuccessfully &&
         BuildTask.Result.IsRenderable &&
         BuildTask.Result.MatchesTextureRevision(textureRevision));

    private void ReportProgress(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        Action<string>[] observers;
        lock (_progressLock)
        {
            _latestProgress = message;
            observers = _progressObservers.ToArray();
        }

        foreach (Action<string> observer in observers)
            observer(message);
    }

    internal async Task<RenderViewSceneBuildResult> JoinAsync(
        Action<string> progress,
        CancellationToken cancellationToken)
    {
        string? latest;
        lock (_progressLock)
        {
            _progressObservers.Add(progress);
            latest = _latestProgress;
        }

        try
        {
            if (latest is not null)
                progress(latest);
            return await BuildTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_progressLock)
                _progressObservers.Remove(progress);
        }
    }
}
