using System.Collections.ObjectModel;
using Avalonia.Controls;
using IW4.Studio.Desktop.ViewModels;

namespace IW4.Studio.Desktop.Workbench.Docking;

/// <summary>
/// Observable state for one fixed workbench region.
/// </summary>
public sealed class DockRegionState : ObservableObject
{
    private readonly ObservableCollection<DockToolState> _tools;
    private double _openSize;

    internal DockRegionState(
        DockRegion region,
        DockRegionSizeLimits sizeLimits,
        IEnumerable<DockToolState> tools)
    {
        Region = region;
        SizeLimits = sizeLimits ?? throw new ArgumentNullException(nameof(sizeLimits));
        _openSize = sizeLimits.Initial;
        _tools = new ObservableCollection<DockToolState>(
            tools ?? throw new ArgumentNullException(nameof(tools)));
        Tools = new ReadOnlyObservableCollection<DockToolState>(_tools);
    }

    public DockRegion Region { get; }

    public DockRegionSizeLimits SizeLimits { get; }

    public ReadOnlyObservableCollection<DockToolState> Tools { get; }

    internal DockToolState? ActiveTool { get; private set; }

    public string? ActiveToolId => ActiveTool?.Id;

    public string ActiveToolTitle => ActiveTool?.Title ?? string.Empty;

    public bool IsOpen => ActiveTool is not null;

    public double MinimumLayoutSize => IsOpen ? SizeLimits.Minimum : 0;

    /// <summary>
    /// The last requested open size. Collapsing a region does not discard it.
    /// </summary>
    public GridLength LayoutSize
    {
        get => new(IsOpen ? _openSize : 0);
        set
        {
            if (IsOpen && value.IsAbsolute)
                SetProperty(ref _openSize, SizeLimits.Clamp(value.Value));
        }
    }

    internal void SetActiveTool(DockToolState? tool)
    {
        if (tool is not null && !_tools.Contains(tool))
            throw new ArgumentException("The active tool must belong to this region.", nameof(tool));

        if (ReferenceEquals(ActiveTool, tool))
            return;

        bool wasOpen = IsOpen;
        ActiveTool?.SetActive(false);
        ActiveTool = tool;
        ActiveTool?.SetActive(true);
        OnPropertyChanged(nameof(ActiveToolId));
        OnPropertyChanged(nameof(ActiveToolTitle));
        if (wasOpen == IsOpen)
            return;

        OnPropertyChanged(nameof(IsOpen));
        OnPropertyChanged(nameof(MinimumLayoutSize));
        OnPropertyChanged(nameof(LayoutSize));
    }

    internal void Move(int oldIndex, int newIndex)
    {
        _tools.Move(oldIndex, newIndex);

        int start = Math.Min(oldIndex, newIndex);
        int end = Math.Max(oldIndex, newIndex);
        for (int index = start; index <= end; index++)
            _tools[index].SetPosition(index);
    }
}
