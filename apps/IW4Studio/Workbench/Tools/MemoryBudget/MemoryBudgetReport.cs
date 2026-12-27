using IW4.Game.Zone;
using IW4.Loaders.Database.Planning;
using IW4.Studio.Documents;
using IW4.Studio.Documents.Memory;

namespace IW4.Studio.Desktop.Workbench.Tools.MemoryBudget;

public sealed class MemoryBudgetReport
{
    internal MemoryBudgetReport(FastFileWorkspace workspace, ZoneMemoryBreakdown applied, long revision)
    {
        Revision = revision;
        XFile? opened = workspace.IsBlank ? null : workspace.LoadedZone.XFile;
        Ps3ZoneMemory? original = opened is null ? null : Ps3ZoneMemory.Measure(opened);
        Ps3ZoneMemory target = Ps3ZoneMemory.Measure(applied.Layout);
        Ps3ZoneMemory dependencies = workspace.PeakDependencyMemory;
        bool multiplayer = workspace.ZonePlanProfileName == DbDefaultZoneDependencyLoader.DefaultMpProfile ||
            (workspace.ZonePlanProfileName is null && !workspace.IsBlank &&
             DefaultMpZoneLoadPlanner.SupportsTarget(workspace.SourcePath));

        Main = new("Main", target.MainBytes, dependencies.MainBytes, original?.MainBytes,
            multiplayer ? Ps3ZoneMemory.MpMainBytes : null, multiplayer ? Ps3ZoneMemory.MpAdjustedMainBytes : null);
        Local = new("RSX", target.LocalBytes, dependencies.LocalBytes, original?.LocalBytes,
            multiplayer ? Ps3ZoneMemory.MpLocalBytes : null);
        Scope = workspace.ZonePlanProfileName is null
            ? "Target only. Dependencies excluded."
            : $"Peak zone allocations with {workspace.ZonePlanProfileName} dependencies.";
        int skipped = workspace.DependencyGraph?.Nodes.Count(node =>
            node.Status == DbDependencyRequestLoadStatus.SkippedOptional) ?? 0;
        if (skipped == 1) Scope += " 1 optional file skipped.";
        if (skipped > 1) Scope += $" {skipped} optional files skipped.";
        Limits = multiplayer
            ? "Stock MP uses a 167 or 169 MiB main arena. Other runtime allocations share both arenas, reducing available memory."
            : "Only zone allocations are known for this file. Other runtime allocations are excluded.";

        var zones = new List<MemoryBudgetRow>
        {
            new(workspace.IsBlank ? "New fastfile" : Path.GetFileName(workspace.SourcePath), "Target", target)
        };
        foreach (WorkspaceZone zone in workspace.LoadedZones)
        {
            if (zone.IsTarget || zone.PeakDependencyContribution == default) continue;
            zones.Add(new(Path.GetFileName(zone.PhysicalPath), zone.IsActive ? "Dependency" : "Retired after peak",
                zone.PeakDependencyContribution));
        }
        Zones = zones;
        Blocks = CaptureBlocks(applied.Layout, opened);
        Assets = applied.Assets.Select(item => new MemoryBudgetRow(
            string.IsNullOrEmpty(item.Root.OriginalSerializedName) ? item.Root.EntryId : item.Root.OriginalSerializedName,
            item.Root.SerializedType.ToString(), item.Memory, item.Root)).ToArray();
    }

    internal long Revision { get; }
    public MemoryArenaUsage Main { get; }
    public MemoryArenaUsage Local { get; }
    public string Scope { get; }
    public string Limits { get; }
    internal IReadOnlyList<MemoryBudgetRow> Zones { get; }
    internal IReadOnlyList<MemoryBudgetRow> Blocks { get; }
    internal IReadOnlyList<MemoryBudgetRow> Assets { get; }

    private static MemoryBudgetRow[] CaptureBlocks(XFile layout, XFile? opened)
    {
        var rows = new MemoryBudgetRow[XFile.BlockCount];
        for (int i = 0; i < rows.Length; i++)
        {
            var block = (XFileBlockType)i;
            long bytes = Ps3ZoneMemory.AlignedBytes(layout[block]);
            string change = opened is null ? "No baseline" :
                MemoryArenaUsage.Delta(bytes - Ps3ZoneMemory.AlignedBytes(opened[block]));
            rows[i] = new($"{block} - {layout[block]:N0} bytes", change,
                Ps3ZoneMemory.IsLocal(block) ? new(0, bytes) : new(bytes, 0));
        }
        return rows;
    }
}
