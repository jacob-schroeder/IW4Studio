using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace IW4.Render.Shaders;

internal record RsxShaderLoweringResult
{
    private readonly bool _blocked;

    internal RsxShaderLoweringResult(string? source, ImmutableArray<string> blockers)
    {
        Source = source;
        Blockers = blockers;
        _blocked = blockers.Any(IsLoweringBlocker);
    }

    internal string? Source { get; init; }
    internal ImmutableArray<string> Blockers { get; }

    [MemberNotNullWhen(true, nameof(Source))]
    internal bool IsReady => Source is not null && !_blocked;

    private static bool IsLoweringBlocker(string blocker) =>
        blocker.Contains("invalid", StringComparison.Ordinal) ||
        blocker.Contains("missing", StringComparison.Ordinal) ||
        blocker.Contains("unsupported", StringComparison.Ordinal) ||
        blocker.Contains("unlowered", StringComparison.Ordinal) ||
        blocker.Contains("unmapped", StringComparison.Ordinal);
}
