using System.Globalization;
using Avalonia;
using Avalonia.Media;

namespace IW4.Studio.Desktop.Editors;

internal static class EditorDrawing
{
    internal static void DrawClippedText(
        DrawingContext context,
        string text,
        Rect bounds,
        double fontSize,
        IBrush brush,
        FontWeight fontWeight = default)
    {
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(
                Typeface.Default.FontFamily,
                FontStyle.Normal,
                fontWeight == default ? FontWeight.Normal : fontWeight),
            fontSize,
            brush)
        {
            MaxTextWidth = Math.Max(1, bounds.Width),
            MaxTextHeight = Math.Max(1, bounds.Height),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };
        using (context.PushClip(bounds))
            context.DrawText(formatted, bounds.Position);
    }

    internal static StreamGeometry CreatePolygon(IReadOnlyList<Point> points)
    {
        var geometry = new StreamGeometry();
        if (points.Count == 0)
            return geometry;

        using StreamGeometryContext path = geometry.Open();
        path.BeginFigure(points[0], isFilled: true);
        for (int index = 1; index < points.Count; index++)
            path.LineTo(points[index]);
        path.EndFigure(isClosed: true);
        return geometry;
    }
}
