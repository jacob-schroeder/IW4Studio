using IW4.Game.Zone;
using IW4.Linker.Contracts;

namespace IW4.Studio.Desktop.Workbench.Tools.MemoryBudget;

public sealed record MemoryBudgetRow(string Name, string Detail, Ps3ZoneMemory Memory, LinkRoot? Root = null)
{
    public string MainText => Format(Memory.MainBytes);
    public string LocalText => Format(Memory.LocalBytes);
    internal long TotalBytes => Memory.MainBytes + Memory.LocalBytes;
    public string TotalText => Format(TotalBytes);
    public bool IsAsset => Root is not null;
    public bool CanOpen => Root?.Asset is not null;
    public string ToolTip => $"{Name}{Environment.NewLine}Main {Memory.MainBytes:N0} bytes - RSX {Memory.LocalBytes:N0} bytes";

    private static string Format(long bytes) => bytes == 0 ? "—" : MemoryArenaUsage.Size(bytes);
}
