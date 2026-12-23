using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace IW4.Studio.Desktop.Editors.Inspector;

public sealed partial class InspectorColorPickerWindow : Window
{
    public InspectorColorPickerWindow()
    {
        InitializeComponent();
        Icon = AppIcon.Create();
    }

    internal InspectorColorPickerWindow(
        string propertyName,
        InspectorColorValue initialValue)
        : this()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);

        Title = $"Select {propertyName} color";
        ColorTitle.Text = $"{propertyName} color";
        ColorView.Color = initialValue.ToColor(includeAlpha: true);
    }

    internal InspectorColorValue SelectedColor => ToInspectorColor(ColorView.Color);

    private void CancelButton_Click(
        object? sender,
        RoutedEventArgs e) =>
        Close((InspectorColorValue?)null);

    private void SetButton_Click(
        object? sender,
        RoutedEventArgs e) =>
        Close(SelectedColor);

    private static InspectorColorValue ToInspectorColor(Color color) =>
        new(
            color.R / (float)byte.MaxValue,
            color.G / (float)byte.MaxValue,
            color.B / (float)byte.MaxValue,
            color.A / (float)byte.MaxValue);
}
