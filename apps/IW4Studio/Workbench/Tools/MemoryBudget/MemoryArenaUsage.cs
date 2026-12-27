using IW4.Studio.Desktop.Workbench.Tools.Diagnostics;

namespace IW4.Studio.Desktop.Workbench.Tools.MemoryBudget;

public sealed class MemoryArenaUsage
{
    private readonly long _peak;
    private readonly long? _limit;
    private readonly long? _reducedLimit;
    private readonly long? _opened;

    internal MemoryArenaUsage(string name, long target, long dependencies, long? opened,
        long? limit, long? reducedLimit = null)
    {
        Name = name;
        Target = target;
        Dependencies = dependencies;
        _peak = target + dependencies;
        _opened = opened;
        _limit = limit;
        _reducedLimit = reducedLimit;
    }

    public string Name { get; }
    private long Target { get; }
    private long Dependencies { get; }
    public bool HasLimit => _limit.HasValue;
    public bool IsOver => _peak > _limit;
    // The last 5% is a visual warning only. The engine can exhaust PMem earlier.
    public bool IsNear => !IsOver && _peak >= (_reducedLimit ?? _limit) * 0.95;
    public double Percent => _limit is long limit ? Math.Min(100, _peak * 100d / limit) : 0;
    public string PeakText => HasLimit ? Number(_peak) : MiB(_peak);
    public string Capacity => _limit is long limit
        ? $" / {(_reducedLimit is long lower ? $"{Number(lower)}–" : "")}{MiB(limit)}"
        : "";
    public string Status => $"{Name} {PeakText}{Capacity}" + Warning;
    private string Warning
    {
        get
        {
            if (IsOver) return " - over";
            if (_peak > _reducedLimit) return " - over reduced limit";
            return IsNear ? " - near" : "";
        }
    }
    public string TargetText => MiB(Target);
    public string DependenciesText => MiB(Dependencies);
    public string Change => _opened is long opened ? Delta(Target - opened) : "No baseline";
    public string Margin
    {
        get
        {
            if (_limit is not long limit) return "No verified limit";
            if (IsOver) return $"{Size(_peak - limit)} over limit";
            if (_peak > _reducedLimit) return "Exceeds reduced arena";
            long remaining = (_reducedLimit ?? limit) - _peak;
            return $"{Size(remaining)} below {(_reducedLimit.HasValue ? "reduced " : "")}limit";
        }
    }

    internal WorkbenchDiagnosticSeverity Severity => IsOver ? WorkbenchDiagnosticSeverity.Error :
        IsNear ? WorkbenchDiagnosticSeverity.Warning : WorkbenchDiagnosticSeverity.Information;

    private static string Number(long bytes) => (bytes / 1048576d).ToString(bytes < 1048576 ? "0.###" : "0.##");
    private static string MiB(long bytes) => $"{Number(bytes)} MiB";
    internal static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes:N0} B",
        < 1048576 => $"{bytes / 1024d:0.##} KiB",
        _ => MiB(bytes)
    };
    internal static string Delta(long bytes) => bytes == 0 ? "Unchanged" :
        (bytes > 0 ? "+" : "−") + Size(Math.Abs(bytes));
}
