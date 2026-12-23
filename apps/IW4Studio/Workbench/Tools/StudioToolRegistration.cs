using Avalonia.Controls;
using IW4.Studio.Desktop.Workbench.Docking;

namespace IW4.Studio.Desktop.Workbench.Tools;

/// <summary>
/// Desktop composition entry pairing immutable docking metadata with one
/// reusable tool view.
/// </summary>
public sealed class StudioToolRegistration
{
    public StudioToolRegistration(
        DockToolDescriptor descriptor,
        Control content)
    {
        Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        Content = content ?? throw new ArgumentNullException(nameof(content));
    }

    public DockToolDescriptor Descriptor { get; }

    public Control Content { get; }
}
