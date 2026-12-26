using IW4.Game.Zone;
using IW4.Loaders.Database.Planning;
using IW4.Studio.Documents;
using static IW4.Studio.Desktop.Workbench.Tools.Diagnostics.WorkbenchDiagnosticSeverity;

namespace IW4.Studio.Desktop.Workbench.Tools.Diagnostics;

internal static class MemoryBudgetDiagnostics
{
    public const string Source = "Memory budget";

    public static IEnumerable<WorkbenchDiagnostic> Describe(
        FastFileWorkspace workspace, XFile applied, long revision, bool hasDrafts)
    {
        XFile? opened = workspace.IsBlank ? null : workspace.LoadedZone.XFile;
        Ps3ZoneMemory original = opened is null ? default : Ps3ZoneMemory.Measure(opened);
        Ps3ZoneMemory target = Ps3ZoneMemory.Measure(applied);
        Ps3ZoneMemory peak = target + workspace.PeakDependencyMemory;
        bool multiplayer = workspace.ZonePlanProfileName == DbDefaultZoneDependencyLoader.DefaultMpProfile ||
            (workspace.ZonePlanProfileName is null && !workspace.IsBlank &&
             DefaultMpZoneLoadPlanner.SupportsTarget(workspace.SourcePath));
        string scope = workspace.ZonePlanProfileName is null
            ? "Target only. Dependencies excluded."
            : "Peak per arena with loaded dependencies while the target is resident.";
        yield return new("scope", Information, Source, $"Applied revision {revision:N0} - {scope}");
        if (hasDrafts)
            yield return new("drafts", Warning, Source, "Unapplied edits are excluded. Apply changes and check again.");

        yield return Arena("Main", target.MainBytes, original.MainBytes, peak.MainBytes,
            multiplayer ? Ps3ZoneMemory.MpMainBytes : null, Ps3ZoneMemory.MpAdjustedMainBytes);
        yield return Arena("RSX local", target.LocalBytes, original.LocalBytes, peak.LocalBytes,
            multiplayer ? Ps3ZoneMemory.MpLocalBytes : null);
        yield return new("limits", Information, Source, multiplayer
            ? "Stock PS3 MP arena sizes include other game allocations. Zone totals alone cannot confirm a safe load."
            : "Showing zone sizes only. Stock multiplayer limits require a recognized MP fastfile.");

        for (int i = 0; i < XFile.BlockCount; i++)
        {
            var block = (XFileBlockType)i;
            long bytes = Ps3ZoneMemory.AlignedBytes(applied[block]);
            long previous = opened is null ? 0 : Ps3ZoneMemory.AlignedBytes(opened[block]);
            if (bytes == 0 && previous == 0) continue;
            string arena = Ps3ZoneMemory.IsLocal(block) ? "RSX local" : "Main";
            yield return new(block.ToString(), Information, Source,
                $"{block} ({arena}) - {applied[block]:N0} bytes, {bytes / 1024:N0} KiB allocated{Change(bytes, previous)}");
        }

        WorkbenchDiagnostic Arena(string name, long current, long before, long total, long? limit, long? adjusted = null)
        {
            string detail = $"{name} - {MiB(total)} MiB";
            WorkbenchDiagnosticSeverity severity = Information;
            if (limit is long maximum)
            {
                string range = adjusted is long lower ? $"{MiB(lower)}-" : "";
                detail += $" of {range}{MiB(maximum)} MiB";
                if (total > maximum)
                {
                    severity = Error;
                    detail += $" - over by {(total - maximum) / 1024:N0} KiB";
                }
                else if (total > adjusted)
                {
                    severity = Warning;
                    detail += " - exceeds the reduced main arena";
                }
            }
            if (workspace.ZonePlanProfileName is not null)
                detail += $" - target {MiB(current)} MiB";
            return new(name, severity, Source, detail + Change(current, before));
        }

        string Change(long current, long before) => opened is null ? "" :
            $" ({(current - before) / 1024:+#,0;-#,0;0} KiB since opening)";
    }

    private static string MiB(long bytes) => (bytes / 1048576d).ToString("0.###");
}
