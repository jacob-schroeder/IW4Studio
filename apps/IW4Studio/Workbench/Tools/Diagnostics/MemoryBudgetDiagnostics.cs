using IW4.Studio.Desktop.Workbench.Tools.MemoryBudget;
using static IW4.Studio.Desktop.Workbench.Tools.Diagnostics.WorkbenchDiagnosticSeverity;

namespace IW4.Studio.Desktop.Workbench.Tools.Diagnostics;

internal static class MemoryBudgetDiagnostics
{
    public const string Source = "Memory budget";

    public static IEnumerable<WorkbenchDiagnostic> Describe(MemoryBudgetReport? report, bool hasDrafts, string? error)
    {
        if (report is null)
        {
            yield return error is null
                ? new("progress", Information, Source, "Measuring applied changes")
                : new("error", Error, Source, error);
            yield break;
        }

        yield return new("scope", Information, Source, $"Applied revision {report.Revision:N0} - {report.Scope}");
        if (hasDrafts)
            yield return new("drafts", Warning, Source, "Unapplied edits are excluded.");
        yield return Arena(report.Main);
        yield return Arena(report.Local);
        yield return new("limits", Information, Source, report.Limits);
        foreach (MemoryBudgetRow row in report.Blocks)
            yield return new(row.Name, Information, Source,
                $"{row.Name} - Main {row.MainText} - RSX {row.LocalText} - {row.Detail}");
    }

    private static WorkbenchDiagnostic Arena(MemoryArenaUsage arena) =>
        new(arena.Name, arena.Severity, Source,
            $"{arena.Status} - {arena.Margin} - Target {arena.TargetText} - {arena.Change} since opening");
}
