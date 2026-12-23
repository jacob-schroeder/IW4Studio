using Avalonia.Controls;
using Avalonia.Interactivity;
using IW4.Studio.Desktop.ViewModels;

namespace IW4.Studio.Desktop.Editors.Sound;

public sealed partial class SoundPreviewTransport : UserControl
{
    public SoundPreviewTransport() => InitializeComponent();

    private void PlayPauseButton_Click(object? sender, RoutedEventArgs e) =>
        (DataContext as SoundPreviewViewModel)?.TogglePlayback();
}
