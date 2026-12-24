namespace IW4.Render.EditorPreview;

/// <summary>
/// Immutable result of atomically preparing the authored material groups for
/// one XModel LOD. A blocked group is never partially submitted.
/// </summary>
internal sealed class XModelViewerUploadResult
{
    internal XModelViewerUploadResult(
        int executableGroupCount,
        int blockedGroupCount,
        IReadOnlyList<string> diagnostics)
    {
        if (executableGroupCount < 0)
            throw new ArgumentOutOfRangeException(nameof(executableGroupCount));
        if (blockedGroupCount < 0)
            throw new ArgumentOutOfRangeException(nameof(blockedGroupCount));
        ArgumentNullException.ThrowIfNull(diagnostics);

        ExecutableGroupCount = executableGroupCount;
        BlockedGroupCount = blockedGroupCount;
        Diagnostics = Array.AsReadOnly(diagnostics.ToArray());
    }

    internal int ExecutableGroupCount { get; }

    internal int BlockedGroupCount { get; }

    internal IReadOnlyList<string> Diagnostics { get; }

    internal static bool StatusEquals(XModelViewerUploadResult? left, XModelViewerUploadResult? right) =>
        ReferenceEquals(left, right) ||
        left is not null &&
        right is not null &&
        left.ExecutableGroupCount == right.ExecutableGroupCount &&
        left.BlockedGroupCount == right.BlockedGroupCount &&
        left.Diagnostics.SequenceEqual(right.Diagnostics, StringComparer.Ordinal);
}
