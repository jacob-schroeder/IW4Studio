using Avalonia.Controls;
using IW4.Studio.Desktop.Workbench.Docking;
using IW4.Studio.Desktop.Workbench.Tools.AssetDependencies;
using IW4.Studio.Desktop.Workbench.Tools.ConsoleOutput;
using IW4.Studio.Desktop.Workbench.Tools.Diagnostics;
using IW4.Studio.Desktop.Workbench.Tools.DependencyGraph;
using IW4.Studio.Desktop.Workbench.Tools.FastFileAssets;
using IW4.Studio.Desktop.Workbench.Tools.FastFileDetails;
using IW4.Studio.Desktop.Workbench.Tools.GscFindings;
using IW4.Studio.Desktop.Workbench.Tools.GscUsages;
using IW4.Studio.Desktop.Workbench.Tools.ImageFilePak;
using IW4.Studio.Desktop.Workbench.Tools.MapRender;
using IW4.Studio.Desktop.Workbench.Tools.PackFilePak;
using IW4.Studio.Desktop.Workbench.Tools.Properties;
using IW4.Studio.Desktop.Workbench.Tools.ZoneDetails;

namespace IW4.Studio.Desktop.Workbench.Tools;

/// <summary>
/// The complete Studio tool inventory. Adding a future tool is a registration
/// plus its isolated view/view-model folder; the workbench shell does not need
/// another special-case panel.
/// </summary>
public static class StudioToolRegistry
{
    public static IReadOnlyList<StudioToolRegistration> CreateDefault(
        StudioToolContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Array.AsReadOnly<StudioToolRegistration>(
        [
            new StudioToolRegistration(
                new DockToolDescriptor(
                    StudioToolIds.FastFileAssets,
                    "Explorer",
                    "FileTreeOutline",
                    10,
                    isOpenByDefault: true,
                    DockRegion.Left,
                    DockRailGroup.LeftTop),
                new FastFileAssetsNavigatorView
                {
                    DataContext = context.FastFileAssets
                }),
            new StudioToolRegistration(
                new DockToolDescriptor(
                    StudioToolIds.ImageFilePak,
                    "Streamed Images",
                    "ImageMultipleOutline",
                    30,
                    isOpenByDefault: false,
                    DockRegion.Left,
                    DockRailGroup.LeftTop),
                new ImageFilePakToolView
                {
                    DataContext = context.ImageFilePak
                }),
            new StudioToolRegistration(
                new DockToolDescriptor(
                    StudioToolIds.PackFilePak,
                    "Streamed Sounds",
                    "MusicBoxMultipleOutline",
                    40,
                    isOpenByDefault: false,
                    DockRegion.Left,
                    DockRailGroup.LeftTop),
                new PackFilePakToolView
                {
                    DataContext = context.PackFilePak
                }),
            new StudioToolRegistration(
                new DockToolDescriptor(
                    StudioToolIds.ConsoleOutput,
                    "Console Output",
                    "ConsoleLine",
                    10,
                    isOpenByDefault: false,
                    DockRegion.Bottom,
                    DockRailGroup.LeftBottom),
                new ConsoleOutputView
                {
                    DataContext = context.ConsoleOutput
                }),
            new StudioToolRegistration(
                new DockToolDescriptor(
                    StudioToolIds.Diagnostics,
                    "Diagnostics",
                    "Pulse",
                    20,
                    isOpenByDefault: false,
                    DockRegion.Bottom,
                    DockRailGroup.LeftBottom),
                new DiagnosticsView
                {
                    DataContext = context.Diagnostics
                }),
            new StudioToolRegistration(
                new DockToolDescriptor(
                    StudioToolIds.GscFindings,
                    "GSC Errors",
                    "CodeBracesBox",
                    30,
                    isOpenByDefault: false,
                    DockRegion.Bottom,
                    DockRailGroup.LeftBottom),
                new GscFindingsToolView
                {
                    DataContext = context.GscFindings
                }),
            new StudioToolRegistration(
                new DockToolDescriptor(
                    StudioToolIds.GscUsages,
                    "GSC References",
                    "FileFindOutline",
                    40,
                    isOpenByDefault: false,
                    DockRegion.Bottom,
                    DockRailGroup.LeftBottom),
                new GscUsagesToolView
                {
                    DataContext = context.GscUsages
                }),
            .. CreateLivePreview(context),
            new StudioToolRegistration(
                new DockToolDescriptor(
                    StudioToolIds.Properties,
                    "Properties",
                    "TuneVariant",
                    30,
                    isOpenByDefault: false,
                    DockRegion.Right,
                    DockRailGroup.Right),
                new PropertiesToolView
                {
                    DataContext = context.Properties
                }),
            new StudioToolRegistration(
                new DockToolDescriptor(
                    StudioToolIds.FastFileDetails,
                    "Inspector",
                    "FileDocumentOutline",
                    40,
                    isOpenByDefault: true,
                    DockRegion.Right,
                    DockRailGroup.Right),
                new TabControl
                {
                    Classes = { "studioInspectorTabs" },
                    Padding = new Avalonia.Thickness(0),
                    Items =
                    {
                        new TabItem
                        {
                            Header = "Fastfile",
                            Content = new FastFileDetailsToolView { DataContext = context.FastFileDetails }
                        },
                        new TabItem
                        {
                            Header = "Zone",
                            Content = new ZoneDetailsToolView { DataContext = context.ZoneDetails }
                        }
                    }
                }),
            new StudioToolRegistration(
                new DockToolDescriptor(
                    StudioToolIds.AssetDependencies,
                    "Dependencies",
                    "SourceBranch",
                    50,
                    isOpenByDefault: false,
                    DockRegion.Right,
                    DockRailGroup.Right),
                new AssetDependenciesToolView
                {
                    DataContext = context.AssetDependencies
                }),
            new StudioToolRegistration(
                new DockToolDescriptor(
                    StudioToolIds.DependencyGraph,
                    "Dependency Graph",
                    "GraphOutline",
                    60,
                    isOpenByDefault: false,
                    DockRegion.Right,
                    DockRailGroup.Right),
                new DependencyGraphToolView
                {
                    DataContext = context.DependencyGraph
                })
        ]);
    }

    private static IEnumerable<StudioToolRegistration> CreateLivePreview(
        StudioToolContext context)
    {
        if (!context.LivePreview.CanLaunch)
            yield break;

        yield return new StudioToolRegistration(
            new DockToolDescriptor(
                StudioToolIds.LivePreview,
                "Live Preview",
                "MapOutline",
                10,
                isOpenByDefault: false,
                DockRegion.Right,
                DockRailGroup.Right),
            new MapRenderToolView
            {
                DataContext = context.LivePreview
            });
    }
}
