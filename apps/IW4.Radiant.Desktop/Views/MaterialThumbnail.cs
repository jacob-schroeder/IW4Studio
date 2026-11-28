using System.ComponentModel;
using Avalonia.Media.Imaging;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.Views;

internal sealed class MaterialThumbnail(MaterialSource material) : INotifyPropertyChanged
{
    public string Name => material.Name;
    public bool IsSky => material.IsSky;
    public bool HasNoPreview => !NeedsPreview && Preview is null;
    public Bitmap? Preview { get; private set; }
    internal MaterialSource Material => material;
    internal bool NeedsPreview { get; private set; } = material.PreviewDefinitionAvailable;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void ReleasePreview()
    {
        Bitmap? old = Preview;
        Preview = null;
        NeedsPreview = true;
        PropertyChanged?.Invoke(this, new(nameof(Preview)));
        old?.Dispose();
    }

    internal void CompletePreview(Bitmap? preview)
    {
        NeedsPreview = false;
        Preview = preview;
        PropertyChanged?.Invoke(this, new(nameof(Preview)));
        PropertyChanged?.Invoke(this, new(nameof(HasNoPreview)));
    }
}
