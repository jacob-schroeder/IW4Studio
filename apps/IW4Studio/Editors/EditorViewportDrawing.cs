using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Media;

namespace IW4.Studio.Desktop.Editors;

internal static class EditorViewportDrawing
{
    internal static readonly IReadOnlyList<IBrush> AxisBrushes =
    [
        new SolidColorBrush(Color.FromRgb(250, 141, 124)),
        new SolidColorBrush(Color.FromRgb(130, 214, 142)),
        new SolidColorBrush(Color.FromRgb(138, 182, 255))
    ];

    internal static readonly IReadOnlyList<FormattedText> AxisLabels =
    [
        new("X", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, AxisBrushes[0]),
        new("Y", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, AxisBrushes[1]),
        new("Z", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, AxisBrushes[2])
    ];

    internal static void DrawGrid(DrawingContext context, Pen grid, ViewportProjection projection, Size bounds)
    {
        Point Project(Vector3 point) => projection.Project(point, bounds);

        Vector3 viewCenter = projection.Center;
        double extent = Math.Max(8, projection.UnitsPerPixel * Math.Max(bounds.Width, bounds.Height));
        double spacing = Math.Pow(2, Math.Ceiling(Math.Log2(extent / 12)));
        float originX = (float)(Math.Floor(viewCenter.X / spacing) * spacing);
        float originY = (float)(Math.Floor(viewCenter.Y / spacing) * spacing);
        float reach = (float)(spacing * 14);
        for (int i = -14; i <= 14; i++)
        {
            float x = originX + (float)(i * spacing), y = originY + (float)(i * spacing);
            context.DrawLine(grid, Project(new Vector3(x, originY - reach, 0)), Project(new Vector3(x, originY + reach, 0)));
            context.DrawLine(grid, Project(new Vector3(originX - reach, y, 0)), Project(new Vector3(originX + reach, y, 0)));
        }
    }
}
