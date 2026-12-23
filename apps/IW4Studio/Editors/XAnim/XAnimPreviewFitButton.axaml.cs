using Avalonia.Controls;
using IW4.Studio.Desktop.Editors.XModel;

namespace IW4.Studio.Desktop.Editors.XAnim;

public sealed partial class XAnimPreviewFitButton : Button
{
    public XAnimPreviewFitButton() => InitializeComponent();

    protected override Type StyleKeyOverride => typeof(Button);

    internal XModelPreviewControl? Preview { get; set; }

    protected override void OnClick()
    {
        Preview?.Fit();
        base.OnClick();
    }
}
