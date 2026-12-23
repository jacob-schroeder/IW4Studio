using Avalonia.Controls;
using Avalonia.Interactivity;

namespace IW4.Studio.Desktop.Editors;

public sealed partial class PreviewPlaybackButtons : UserControl
{
    public PreviewPlaybackButtons() => InitializeComponent();

    private void PlayPause_Click(object? sender, RoutedEventArgs e) =>
        (DataContext as IPreviewPlayback)?.TogglePlayback();

    private void Restart_Click(object? sender, RoutedEventArgs e) =>
        (DataContext as IPreviewPlayback)?.RestartPlayback();
}
