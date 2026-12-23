using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using IW4.Render;
using IW4.Studio.Desktop.Editors.XModel;
using IW4.Studio.Desktop.ViewModels;

namespace IW4.Studio.Desktop.Editors.XAnim;

public sealed partial class XAnimEditorView : UserControl
{
    private XAnimPreviewViewModel? _viewModel;
    private bool _startBonePlayback;

    public XAnimEditorView()
    {
        InitializeComponent();
        FitButton.Preview = Preview;
        Preview.AttachCameraInput(PreviewInputSurface);
        Preview.PropertyChanged += Preview_PropertyChanged;
        Preview.RendererStatusChanged += Preview_RendererStatusChanged;

        DataContextChanged += View_DataContextChanged;
        Loaded += (_, _) => StartBonePlaybackIfReady();
        View_DataContextChanged(this, EventArgs.Empty);
    }

    private void View_DataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
            _viewModel.PausePlayback();
        }

        _viewModel = DataContext as XAnimPreviewViewModel;
        if (_viewModel is not null)
            _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        _startBonePlayback = _viewModel?.ShowBoneTracks == true;
        StartBonePlaybackIfReady();
        UpdateUnavailableOverlay();
    }

    private void StartBonePlaybackIfReady()
    {
        if (!_startBonePlayback || !IsLoaded || _viewModel is not { CanPlay: true } vm)
            return;

        _startBonePlayback = false;
        if (!vm.IsPlaying)
            vm.TogglePlayback();
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(XAnimPreviewViewModel.PreviewUnavailableReason) or
            nameof(XAnimPreviewViewModel.ShowModelView) or
            nameof(XAnimPreviewViewModel.ShowUnavailable))
        {
            UpdateUnavailableOverlay();
        }
    }

    private void Preview_PropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != XModelPreviewControl.SceneProperty ||
            sender is not XModelPreviewControl preview)
        {
            return;
        }

        XModelRenderScene? scene = preview.Scene;
        preview.SelectedLodIndex = scene?.DefaultLodIndex ?? -1;
        UpdateUnavailableOverlay();
    }

    private void Preview_RendererStatusChanged(object? sender, EventArgs e) =>
        UpdateUnavailableOverlay();

    private void UpdateUnavailableOverlay()
    {
        XAnimPreviewViewModel? vm = _viewModel;
        if (vm is null)
        {
            PreviewUnavailableOverlay.IsVisible = false;
            return;
        }

        if (vm.ShowModelView && Preview.Scene is not null)
        {
            PreviewUnavailableOverlay.ShowRendererFailure(Preview.RendererFailure);
            return;
        }

        PreviewUnavailableOverlay.Title = vm.PreviewUnavailableTitle;
        PreviewUnavailableOverlay.Reason = vm.PreviewUnavailableReason;
        PreviewUnavailableOverlay.IsVisible = vm.ShowUnavailable;
    }

    protected override void OnDetachedFromVisualTree(
        VisualTreeAttachmentEventArgs e)
    {
        _viewModel?.PausePlayback();
        base.OnDetachedFromVisualTree(e);
    }
}
