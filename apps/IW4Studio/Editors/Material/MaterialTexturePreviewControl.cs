using Avalonia;
using Avalonia.Media;
using IW4.Render.Textures;
using IW4.Render.WebGpu.MaterialPreview;
using Silk.NET.WebGPU;

namespace IW4.Studio.Desktop.Editors.Material;

public sealed unsafe class MaterialTexturePreviewControl : Avalonia.Controls.Image
{
    public static readonly StyledProperty<MaterialPreviewTexture?>
        TextureProperty = AvaloniaProperty.Register<
            MaterialTexturePreviewControl,
            MaterialPreviewTexture?>(nameof(Texture));

    public static readonly StyledProperty<int> SelectedMipLevelProperty =
        AvaloniaProperty.Register<MaterialTexturePreviewControl, int>(
            nameof(SelectedMipLevel));

    public static readonly StyledProperty<bool> UseSrgbReadsProperty =
        AvaloniaProperty.Register<MaterialTexturePreviewControl, bool>(
            nameof(UseSrgbReads));

    private readonly GpuPreviewPresenter<WebGpuMaterialTexturePreviewRenderer> _presenter;
    private readonly PreviewOrbitCamera _camera;
    private MaterialPreviewTexture? _uploadedTexture;
    private string? _rendererFailure;
    private bool _hasSuccessfulUpload;

    public MaterialTexturePreviewControl()
    {
        ClipToBounds = true;
        Focusable = true;
        Stretch = Stretch.Fill;
        _presenter = new(
            this, static gpu => new(gpu), Draw, OnRenderFailure);
        _camera = new PreviewOrbitCamera(
            this, (MathF.PI * 0.75f, MathF.PI * 0.12f, 1f),
            _presenter.RequestRender);
        DetachedFromVisualTree += OnDetached;
    }

    internal event EventHandler? RendererStatusChanged;
    internal string? RendererFailure => _rendererFailure;

    public MaterialPreviewTexture? Texture
    {
        get => GetValue(TextureProperty);
        set => SetValue(TextureProperty, value);
    }

    public int SelectedMipLevel
    {
        get => GetValue(SelectedMipLevelProperty);
        set => SetValue(SelectedMipLevelProperty, value);
    }

    public bool UseSrgbReads
    {
        get => GetValue(UseSrgbReadsProperty);
        set => SetValue(UseSrgbReadsProperty, value);
    }

    public void Fit() => _camera.Reset();

    // The viewport determines the first frame's dimensions before Image has a source.
    protected override Size ArrangeOverride(Size finalSize) => finalSize;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextureProperty || change.Property == UseSrgbReadsProperty)
        {
            _uploadedTexture = null;
            PublishStatus(successfulUpload: false, failure: null);
            _camera?.Reset();
        }
        else if (change.Property == SelectedMipLevelProperty)
        {
            _presenter?.RequestRender();
        }
    }

    private void Draw(
        CommandEncoder* encoder,
        TextureView* colorView,
        int width,
        int height)
    {
        var renderer = _presenter.Renderer;
        if (Texture is { } texture)
        {
            if (!ReferenceEquals(_uploadedTexture, texture))
            {
                renderer.Upload(texture, UseSrgbReads);
                _uploadedTexture = texture;
                PublishStatus(successfulUpload: true, failure: null);
            }
        }
        else
        {
            renderer.ClearTexture();
            _uploadedTexture = null;
            PublishStatus(successfulUpload: false, failure: null);
        }
        renderer.Render(
            encoder,
            colorView,
            width,
            height,
            SelectedMipLevel,
            _camera.Yaw,
            _camera.Pitch,
            _camera.Zoom);
    }

    private void OnRenderFailure(Exception error)
    {
        _uploadedTexture = null;
        PublishStatus(successfulUpload: false, failure: error.Message);
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _uploadedTexture = null;
        PublishStatus(successfulUpload: false, failure: null);
    }

    private void PublishStatus(bool successfulUpload, string? failure)
    {
        if (_hasSuccessfulUpload == successfulUpload &&
            string.Equals(_rendererFailure, failure, StringComparison.Ordinal))
            return;
        _hasSuccessfulUpload = successfulUpload;
        _rendererFailure = failure;
        RendererStatusChanged?.Invoke(this, EventArgs.Empty);
    }
}
