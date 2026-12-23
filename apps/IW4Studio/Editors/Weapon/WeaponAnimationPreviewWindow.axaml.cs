using Avalonia.Controls;
using IW4.Render;
using IW4.Studio.Desktop.ViewModels;

namespace IW4.Studio.Desktop.Editors.Weapon;

internal sealed partial class WeaponAnimationPreviewWindow : Window
{
    private XAnimPreviewViewModel? _previewViewModel;
    private bool _hasPreviewScene;
    private bool _closed;

    public WeaponAnimationPreviewWindow()
    {
        InitializeComponent();
        Icon = AppIcon.Create();
        FitButton.Preview = Preview;
        Preview.AttachCameraInput(PreviewInputSurface);
        Preview.RendererStatusChanged += Preview_RendererStatusChanged;

        Opened += Window_Opened;
        Closed += Window_Closed;
    }

    internal WeaponAnimationPreviewWindow(
        XAnimPreviewViewModel preview,
        XModelRenderScene? scene,
        int selectedLodIndex,
        string assemblyDisplay,
        string camoDisplay,
        bool isMaterialAnimationEnabled)
        : this()
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (scene is not null && selectedLodIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(selectedLodIndex));

        _previewViewModel = preview;
        DataContext = preview;
        Title = $"{preview.Name} — Weapon Animation Preview — IW4 Studio";
        AssemblyDisplayText.Text = string.IsNullOrWhiteSpace(assemblyDisplay)
            ? "Weapon assembly"
            : assemblyDisplay;
        CamoDisplayText.Text = string.IsNullOrWhiteSpace(camoDisplay)
            ? "View model / camo not specified"
            : camoDisplay;
        _hasPreviewScene = scene is not null;
        PreviewUnavailableOverlay.IsVisible = !_hasPreviewScene;
        Preview.Scene = scene;
        Preview.SelectedLodIndex = scene is null ? -1 : selectedLodIndex;
        Preview.IsMaterialAnimationEnabled = isMaterialAnimationEnabled;
    }

    private void Window_Opened(object? sender, EventArgs e)
    {
        Preview.Fit();
        if (_previewViewModel is { CanPlay: true, IsPlaying: false } preview)
            preview.TogglePlayback();
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        if (_closed)
            return;

        _closed = true;
        Opened -= Window_Opened;
        Closed -= Window_Closed;
        Preview.RendererStatusChanged -= Preview_RendererStatusChanged;
        _previewViewModel?.Dispose();
        _previewViewModel = null;
        DataContext = null;
    }

    private void Preview_RendererStatusChanged(object? sender, EventArgs e)
    {
        if (_hasPreviewScene && !_closed)
            PreviewUnavailableOverlay.ShowRendererFailure(Preview.RendererFailure);
    }
}
