using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace IW4.Studio.Desktop.Editors.XModel;

public sealed class XModelBoneTagOverlay : Control
{
    private static readonly IBrush BoneMarkerBrush =
        new SolidColorBrush(Color.FromRgb(255, 194, 92));
    private static readonly IBrush BoneLabelBrush =
        new SolidColorBrush(Color.FromRgb(238, 242, 247));
    private static readonly IPen BoneMarkerPen = new Pen(
        new SolidColorBrush(Color.FromRgb(45, 49, 58)),
        1);
    private XModelPreviewControl? _preview;
    private IReadOnlyList<BoneTagVisual> _boneTags = [];

    internal void Attach(XModelPreviewControl preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (ReferenceEquals(_preview, preview))
            return;

        if (_preview is not null)
        {
            _preview.ProjectedBoneTagsChanged -=
                Preview_ProjectedBoneTagsChanged;
        }

        _preview = preview;
        _preview.ProjectedBoneTagsChanged +=
            Preview_ProjectedBoneTagsChanged;
        RefreshBoneTags();
    }

    internal void Detach()
    {
        if (_preview is null)
            return;

        _preview.ProjectedBoneTagsChanged -=
            Preview_ProjectedBoneTagsChanged;
        _preview = null;
        _boneTags = [];
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_boneTags.Count == 0)
            return;

        using (context.PushClip(new Rect(Bounds.Size)))
        {
            foreach (BoneTagVisual tag in _boneTags)
            {
                context.DrawEllipse(
                    BoneMarkerBrush,
                    BoneMarkerPen,
                    new Rect(
                        tag.Position.X - 3,
                        tag.Position.Y - 3,
                        6,
                        6));
                context.DrawText(
                    tag.Label,
                    new Point(
                        tag.Position.X + 6,
                        tag.Position.Y - tag.Label.Height * 0.5));
            }
        }
    }

    private void Preview_ProjectedBoneTagsChanged(
        object? sender,
        EventArgs e) => RefreshBoneTags();

    private void RefreshBoneTags()
    {
        if (_preview is null || _preview.ProjectedBoneTags.Count == 0)
        {
            _boneTags = [];
            InvalidateVisual();
            return;
        }

        var boneTags = new BoneTagVisual[
            _preview.ProjectedBoneTags.Count];
        for (int index = 0; index < boneTags.Length; index++)
        {
            ProjectedBoneTag projected =
                _preview.ProjectedBoneTags[index];
            var label = new FormattedText(
                projected.Name,
                System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                Typeface.Default,
                10,
                BoneLabelBrush)
            {
                MaxTextWidth = Math.Max(
                    1,
                    _preview.Bounds.Width - projected.Position.X - 10),
                MaxTextHeight = 18,
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis
            };
            boneTags[index] = new BoneTagVisual(
                projected.Position,
                label);
        }

        _boneTags = boneTags;
        InvalidateVisual();
    }
}
