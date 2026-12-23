using Avalonia;
using Avalonia.Controls;

namespace IW4.Studio.Desktop.Editors.XAnim;

public sealed partial class XAnimPreviewUnavailableOverlay : Border
{
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<XAnimPreviewUnavailableOverlay, string?>(nameof(Title));

    public static readonly StyledProperty<string?> ReasonProperty =
        AvaloniaProperty.Register<XAnimPreviewUnavailableOverlay, string?>(nameof(Reason));

    public XAnimPreviewUnavailableOverlay() => InitializeComponent();

    internal void ShowRendererFailure(string? failure)
    {
        IsVisible = !string.IsNullOrWhiteSpace(failure);
        if (IsVisible)
        {
            Title = "OpenGL preview unavailable";
            Reason = failure;
        }
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Reason
    {
        get => GetValue(ReasonProperty);
        set => SetValue(ReasonProperty, value);
    }
}
