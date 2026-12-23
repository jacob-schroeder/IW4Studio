using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace IW4.Studio.Desktop.Workbench.Tools.Diagnostics;

public sealed partial class DiagnosticsView : UserControl
{
    public DiagnosticsView() => AvaloniaXamlLoader.Load(this);
}
