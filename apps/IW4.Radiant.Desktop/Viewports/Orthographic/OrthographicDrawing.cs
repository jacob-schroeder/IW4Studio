using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Media;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Materials;
using IW4.Radiant.Desktop.Rendering;
using Vector = Avalonia.Vector;

namespace IW4.Radiant.Desktop.Viewports.Orthographic;

internal sealed class OrthographicDrawing
{
    private static readonly IBrush BackgroundBrush = Brush("#1B1D21");
    private static readonly IBrush MutedBrush = Brush("#91959E");
    private static readonly IBrush SelectionBrush = Brush("#F2B65B");
    private static readonly IBrush SelectionFill = Brush("#19F2B65B");
    private static readonly IBrush MissingModelFill = Brush("#FF0000");
    private static readonly IBrush VehiclePathBrush = Brush("#72C5B1");
    private static readonly IBrush VehicleIssueBrush = Brush("#EA7774");
    private static readonly IBrush VehicleLookaheadBrush = Brush("#B6A0EA");
    private static readonly Pen MinorGrid = new(Brush("#26292E"));
    private static readonly Pen MajorGrid = new(Brush("#33373E"));
    private static readonly Pen BrushPen = new(Brush("#9AA0AA"));
    private static readonly Pen ClipBrushPen = new(Brush("#D959D9"));
    private static readonly Pen LadderBrushPen = new(Brush("#F2CC33"));
    private static readonly Pen TerrainPen = new(Brush("#84988B"));
    private static readonly Pen EntityPen = new(Brush("#A29AAE"), 1.5);
    private static readonly Pen FxMarkerPen = new(Brush("#E8B66A"), 1.8);
    private static readonly Pen SoundMarkerPen = new(Brush("#79BCE0"), 1.8);
    private static readonly Pen MistGuidePen = new(Brush("#8CC7D1"), 1.4);
    private static readonly Pen MissingModelPen = new(Brush("#7A0000"), 1.5);
    private static readonly Pen TargetPen = new(Brush("#6DB8C4"), 1.2);
    private static readonly Pen VehiclePathPen = new(VehiclePathBrush, 2);
    private static readonly Pen VehicleCyclePen = new(Brush("#E7A85D"), 2);
    private static readonly Pen VehicleIssuePen = new(VehicleIssueBrush, 2);
    private static readonly Pen VehicleHeadingPen = new(VehicleLookaheadBrush, 1.8);
    private static readonly Pen VehicleLookaheadPen = new(VehicleLookaheadBrush, 1.5, DashStyle.Dash);
    private static readonly Pen SelectedPen = new(SelectionBrush, 1.8);
    private static readonly Pen SweepPen = new(Brush("#B859FF"), 1.5);
    private static readonly Pen LeakPathPen = new(Brush("#FF6666"), 2.5);
    private static readonly IBrush LeakPointBrush = Brush("#FFB5B5");
    private static readonly Pen XAxisPen = new(Brush("#BD6165"), 1.5);
    private static readonly Pen YAxisPen = new(Brush("#74AD82"), 1.5);
    private static readonly Pen ZAxisPen = new(Brush("#6B9AC8"), 1.5);

    private readonly OrthographicProjection _projection;
    private MapDocument? _modelWireDocument;
    private long _modelWirePreviewRevision;
    private bool _modelWireTransformPreview;
    private OrthoPlane _modelWirePlane;
    private Size _modelWireSize;
    private double _modelWireZoom;
    private Point _modelWireOrigin;
    private StreamGeometry? _modelWires;
    private StreamGeometry? _selectedModelWires;
    private MapDocument? _curveDocument;
    private readonly Dictionary<MapTerrain, (int Width, int Height, Vector3[] Controls, TerrainWireframe Wire)>
        _curveWires = new(ReferenceEqualityComparer.Instance);
    private MapDocument? _brushPreviewDocument;
    private OrthoPlane _brushPreviewPlane;
    private Size _brushPreviewSize;
    private double _brushPreviewZoom;
    private Point _brushPreviewOrigin;
    private readonly Dictionary<MapBrush, List<(Pen Pen, StreamGeometry Geometry)>> _brushPreviewWires =
        new(ReferenceEqualityComparer.Instance);

    private readonly record struct TerrainWireframe(int Width, int Height, Vector3[] Vertices);

    internal OrthographicDrawing(OrthographicProjection projection) => _projection = projection;
    internal LeakPath? LeakPath { get; set; }
    internal int LeakPointIndex { get; set; }
    internal EntityLabelMode LabelMode { get; set; }
    internal Point? HoverPosition { get; set; }

    internal void Draw(DrawingContext context, EditorSession? session, OrthographicGestures gestures, bool focused)
    {
        context.DrawRectangle(BackgroundBrush, null, new Rect(_projection.Size));
        DrawGrid(context, session?.GridSize ?? 16);
        if (session is not null)
        {
            EditorScene scene = session.Scene;
            MapDocument document = scene.Document;
            if (!ReferenceEquals(_curveDocument, document))
            {
                _curveDocument = document;
                _curveWires.Clear();
            }
            bool transformPreview = session.DeferPreviewLighting;
            Point projectionOrigin = _projection.ToScreen(Vector2.Zero);
            if (!transformPreview || !ReferenceEquals(_brushPreviewDocument, document) ||
                _brushPreviewPlane != _projection.Plane || _brushPreviewSize != _projection.Size ||
                _brushPreviewZoom != _projection.Zoom || _brushPreviewOrigin != projectionOrigin)
            {
                _brushPreviewWires.Clear();
                _brushPreviewDocument = transformPreview ? document : null;
                _brushPreviewPlane = _projection.Plane;
                _brushPreviewSize = _projection.Size;
                _brushPreviewZoom = _projection.Zoom;
                _brushPreviewOrigin = projectionOrigin;
            }
            var selectedObjects = scene.Selection.WholeObjects();
            var liveBrushes = transformPreview ? scene.Selection.Items.Select(EditorSelection.Owner)
                .OfType<MapBrush>().ToHashSet() : null;
            foreach (var brush in document.Brushes)
            {
                bool selected = selectedObjects.Contains(brush);
                if (!selected && liveBrushes is not null && !liveBrushes.Contains(brush))
                {
                    DrawUnchangedBrush(context, brush);
                    continue;
                }
                IReadOnlyList<MapPolygon> polygons = brush.GetPolygons();
                if (selected)
                    DrawPolygon(context, OrthographicGeometry.ConvexHull(polygons.SelectMany(p => p.Vertices).Select(_projection.ToScreen)),
                        SelectionFill, null);
                foreach (var polygon in polygons)
                {
                    bool faceSelected = scene.Selection.Contains(new BrushFaceSelection(brush, polygon.Face));
                    DrawPolygon(context, polygon.Vertices.Select(_projection.ToScreen).ToArray(), faceSelected ? SelectionFill : null,
                        selected || faceSelected ? SelectedPen : BrushOutlinePen(polygon));
                }
            }
            foreach (var terrain in document.Terrains)
                DrawTerrain(context, WireframeFor(terrain), selectedObjects.Contains(terrain), !terrain.IsCurve);
            DrawModelWireframes(context, scene, session.DeferPreviewLighting);
            var labels = new List<(string Text, Point Position, IBrush Brush, bool Priority)>();
            MapEntity? hovered = null;
            double hoverDistance = double.PositiveInfinity;
            if (HoverPosition is { } pointer && !gestures.IsActive)
                foreach (MapEntity entity in scene.Document.Entities.Where(PointEntityGeometry.IsPointEntity))
                {
                    if (!scene.CanSelect(entity) || scene.Bounds(entity) is not { } hoverBounds ||
                        !_projection.ScreenBounds(hoverBounds.Min, hoverBounds.Max).Inflate(5).Contains(pointer)) continue;
                    double distance = OrthographicGeometry.Distance(_projection.ToScreen(EditorSession.EntityOrigin(entity)), pointer);
                    if (distance >= hoverDistance) continue;
                    hovered = entity;
                    hoverDistance = distance;
                }
            foreach (var entity in scene.Document.Entities.Where(PointEntityGeometry.IsPointEntity))
            {
                Vector3 origin = EditorSession.EntityOrigin(entity);
                bool selected = scene.Selection.Contains(entity);
                bool priorityLabel = selected || ReferenceEquals(entity, hovered);
                bool showLabel = LabelMode == EntityLabelMode.All ||
                    (LabelMode == EntityLabelMode.Selected ? selected : priorityLabel || _projection.Zoom >= 0.35);
                if (MistPainting.IsPainted(entity) && !selected)
                {
                    if (scene.MistPaintingActive)
                    {
                        Point guide = _projection.ToScreen(origin);
                        context.DrawEllipse(null, MistGuidePen, guide, 3, 3);
                        context.DrawLine(MistGuidePen, guide - new Vector(5, 0), guide + new Vector(5, 0));
                        context.DrawLine(MistGuidePen, guide - new Vector(0, 5), guide + new Vector(0, 5));
                    }
                    continue;
                }
                bool missingModel = false;
                if (XModelGeometry.IsModel(entity))
                {
                    if (scene.PreviewModelForEntity(entity) is { } model)
                    {
                        if (showLabel) labels.Add((model.Name, _projection.ToScreen(origin) + new Vector(7, 7),
                            selected ? SelectionBrush : MutedBrush, priorityLabel));
                        continue;
                    }
                    missingModel = true;
                }
                if (scene.Bounds(entity) is not { } entityBounds) continue;
                Rect rect = _projection.ScreenBounds(entityBounds.Min, entityBounds.Max);
                bool isFxMarker = entity.ClassName == "fx_origin";
                bool isSoundMarker = isFxMarker && entity.Properties.GetValueOrDefault("is_sound") == "1";
                Pen markerPen = selected ? SelectedPen : isSoundMarker ? SoundMarkerPen : isFxMarker ? FxMarkerPen : EntityPen;
                if (!missingModel && entity.ClassName == "trigger_radius")
                    foreach (var line in PointEntityGeometry.GetRadiusLines(entity))
                        context.DrawLine(markerPen, _projection.ToScreen(line.A), _projection.ToScreen(line.B));
                else
                    context.DrawRectangle(missingModel ? MissingModelFill : selected ? SelectionFill : null,
                        missingModel ? MissingModelPen : markerPen, rect);
                Point center = _projection.ToScreen(origin);
                if (selected && isSoundMarker)
                    foreach (var line in PointEntityGeometry.GetSoundRangeLines(entity))
                        context.DrawLine(SoundMarkerPen, _projection.ToScreen(line.A), _projection.ToScreen(line.B));
                Vector3[] spawnArrow = _projection.Plane == OrthoPlane.Top
                    ? PointEntityGeometry.GetSpawnArrow(entity) : [];
                if (spawnArrow.Length != 0)
                    DrawPolygon(context, spawnArrow.Select(_projection.ToScreen).ToArray(), markerPen.Brush, null);
                else
                {
                    context.DrawLine(markerPen, center - new Vector(4, 0), center + new Vector(4, 0));
                    context.DrawLine(markerPen, center - new Vector(0, 4), center + new Vector(0, 4));
                }
                // FX and sound can share X/Y while differing in height. Keep their labels
                // in separate screen-space rows in Top view instead of drawing over each other.
                double labelY = rect.Top + (isSoundMarker && _projection.Plane == OrthoPlane.Top ? 12 : -2);
                if (showLabel) labels.Add((isSoundMarker ? "Sound" : isFxMarker ? "FX" : entity.ClassName,
                    new Point(rect.Right + 5, labelY), selected ? SelectionBrush :
                    isSoundMarker ? SoundMarkerPen.Brush ?? MutedBrush :
                    isFxMarker ? FxMarkerPen.Brush ?? MutedBrush : MutedBrush, priorityLabel));
                if (spawnArrow.Length == 0 && !VehiclePathPreview.IsNode(entity) &&
                    (entity.Properties.ContainsKey("angles") || entity.Properties.ContainsKey("angle")))
                    try
                    {
                        Point forward = _projection.ToScreen(origin + EntityOrientation.Forward(EntityOrientation.Read(entity)) * 32);
                        DrawArrow(context, center, forward, markerPen);
                    }
                    catch (ArgumentException) { }
            }
            DrawEntityLabels(context, labels);
            MapEntity? selectedVehicle = scene.Selection.Items.OfType<MapEntity>().FirstOrDefault(VehiclePathPreview.IsNode);
            DrawTargets(context, scene, selectedVehicle is not null);
            if (session.Selection.Active is MapEntity { ClassName: "light" } selectedLight &&
                MapLight.TryCreate(selectedLight, scene.ResolveTargets(selectedLight), out MapLight sweepLight, out _) && sweepLight.IsMoving)
            {
                foreach (Vector3 direction in new[] { sweepLight.SweepStartDirection, sweepLight.SweepEndDirection })
                {
                    Point origin = _projection.ToScreen(sweepLight.Origin);
                    Point endpoint = _projection.ToScreen(sweepLight.Origin + direction * sweepLight.Radius);
                    context.DrawLine(SweepPen, origin, endpoint);
                    context.DrawEllipse(Brushes.Black, SweepPen, endpoint, 5, 5);
                }
            }
            if (selectedVehicle is not null) DrawVehiclePath(context, scene.Document, selectedVehicle);
            if (session.SelectionBounds is { } bounds)
                DrawSelection(context, session, bounds.Min, bounds.Max);
            if (session.Tool == EditorTool.Vertex) DrawVertices(context, session);
            if (gestures.MarqueeBounds is { } marquee)
                context.DrawRectangle(SelectionFill, new Pen(SelectionBrush, 1, DashStyle.Dash), marquee);
            if (gestures.HasClipPreview) DrawClip(context, session, gestures);
            if (gestures.IsCreating)
                DrawCreation(context, session, gestures);
            if (session.Tool == EditorTool.Sculpt && _projection.Plane == OrthoPlane.Top && gestures.PointerInside)
            {
                double radius = session.SculptRadius * _projection.Zoom;
                context.DrawEllipse(null, SelectedPen, gestures.CursorScreen, radius, radius);
                context.DrawLine(SelectedPen, gestures.CursorScreen - new Vector(4, 0), gestures.CursorScreen + new Vector(4, 0));
                context.DrawLine(SelectedPen, gestures.CursorScreen - new Vector(0, 4), gestures.CursorScreen + new Vector(0, 4));
            }
        }
        else
        {
            _brushPreviewWires.Clear();
            _brushPreviewDocument = null;
        }
        if (LeakPath is { } path)
        {
            for (int index = 1; index < path.Points.Count; index++)
                context.DrawLine(LeakPathPen, _projection.ToScreen(path.Points[index - 1]),
                    _projection.ToScreen(path.Points[index]));
            Point current = _projection.ToScreen(path.Points[LeakPointIndex]);
            context.DrawEllipse(LeakPointBrush, LeakPathPen, current, 5, 5);
        }
        if (focused)
            context.DrawRectangle(null, new Pen(Brush("#6F7787")), new Rect(_projection.Size).Deflate(0.5));
    }

    private void DrawModelWireframes(DrawingContext context, EditorScene scene, bool transformPreview)
    {
        MapDocument document = scene.Document;
        Point origin = _projection.ToScreen(Vector2.Zero);
        if (!ReferenceEquals(_modelWireDocument, document) ||
            !transformPreview && _modelWirePreviewRevision != scene.ModelPreviewRevision ||
            _modelWireTransformPreview != transformPreview ||
            _modelWirePlane != _projection.Plane ||
            _modelWireSize != _projection.Size || _modelWireZoom != _projection.Zoom || _modelWireOrigin != origin)
        {
            _modelWireDocument = document;
            _modelWirePreviewRevision = scene.ModelPreviewRevision;
            _modelWireTransformPreview = transformPreview;
            _modelWirePlane = _projection.Plane;
            _modelWireSize = _projection.Size;
            _modelWireZoom = _projection.Zoom;
            _modelWireOrigin = origin;
            _modelWires = new StreamGeometry();
            _selectedModelWires = new StreamGeometry();
            using StreamGeometryContext normal = _modelWires.Open();
            using StreamGeometryContext selected = _selectedModelWires.Open();
            Rect viewport = new(_projection.Size);
            foreach (MapEntity entity in document.Entities.Where(XModelGeometry.IsModel))
            {
                if (scene.PreviewModelForEntity(entity) is not { } model) continue;
                var bounds = XModelGeometry.Bounds(entity, model);
                Rect screenBounds = _projection.ScreenBounds(bounds.Min, bounds.Max);
                if (!viewport.Intersects(screenBounds)) continue;
                bool isSelected = scene.Selection.Contains(entity);
                if (transformPreview && isSelected) continue;
                StreamGeometryContext path = isSelected ? selected : normal;
                // At overview scale triangles merge into a dense blot. Draw a selected
                // model's live footprint below during a drag, then restore its mesh on release.
                if (!isSelected && Math.Max(screenBounds.Width, screenBounds.Height) < 72)
                {
                    path.BeginFigure(new Point(screenBounds.Left, screenBounds.Top), false);
                    path.LineTo(new Point(screenBounds.Right, screenBounds.Top));
                    path.LineTo(new Point(screenBounds.Right, screenBounds.Bottom));
                    path.LineTo(new Point(screenBounds.Left, screenBounds.Bottom));
                    path.EndFigure(true);
                    continue;
                }
                foreach (var triangle in XModelGeometry.GetTriangles(entity, model))
                {
                    path.BeginFigure(_projection.ToScreen(triangle.A.Position), false);
                    path.LineTo(_projection.ToScreen(triangle.B.Position));
                    path.LineTo(_projection.ToScreen(triangle.C.Position));
                    path.EndFigure(true);
                }
            }
        }
        if (_modelWires is not null) context.DrawGeometry(null, EntityPen, _modelWires);
        if (_selectedModelWires is not null) context.DrawGeometry(null, SelectedPen, _selectedModelWires);
        if (transformPreview)
            foreach (MapEntity entity in scene.Selection.Items.OfType<MapEntity>().Where(XModelGeometry.IsModel))
                if (scene.PreviewModelForEntity(entity) is { } model)
                {
                    var bounds = XModelGeometry.Bounds(entity, model);
                    context.DrawRectangle(null, SelectedPen, _projection.ScreenBounds(bounds.Min, bounds.Max));
                }
    }

    private void DrawGrid(DrawingContext context, float gridSize)
    {
        double step = Math.Max(0.25, gridSize);
        while (step * _projection.Zoom < 12) step *= 2;
        Vector2 minimum = _projection.ToWorld(new Point(0, _projection.Size.Height));
        Vector2 maximum = _projection.ToWorld(new Point(_projection.Size.Width, 0));
        double firstX = Math.Ceiling(minimum.X / step), lastX = Math.Floor(maximum.X / step);
        double firstY = Math.Ceiling(minimum.Y / step), lastY = Math.Floor(maximum.Y / step);
        for (double i = firstX; i <= lastX; i++)
        {
            double x = _projection.ToScreen(new Vector2((float)(i * step), 0)).X;
            bool major = i % 8 == 0;
            context.DrawLine(major ? MajorGrid : MinorGrid, new Point(x, 0), new Point(x, _projection.Size.Height));
            if (major) DrawText(context, (i * step).ToString("G", CultureInfo.InvariantCulture), new Point(x + 3, 4), MutedBrush, 10);
        }
        for (double i = firstY; i <= lastY; i++)
        {
            double y = _projection.ToScreen(new Vector2(0, (float)(i * step))).Y;
            bool major = i % 8 == 0;
            context.DrawLine(major ? MajorGrid : MinorGrid, new Point(0, y), new Point(_projection.Size.Width, y));
            if (major && y > 16) DrawText(context, (i * step).ToString("G", CultureInfo.InvariantCulture), new Point(4, y + 2), MutedBrush, 10);
        }
        Point origin = _projection.ToScreen(Vector2.Zero);
        context.DrawLine(HorizontalAxisPen, new Point(0, origin.Y), new Point(_projection.Size.Width, origin.Y));
        context.DrawLine(VerticalAxisPen, new Point(origin.X, 0), new Point(origin.X, _projection.Size.Height));
    }

    private TerrainWireframe WireframeFor(MapTerrain terrain)
    {
        if (!terrain.IsCurve) return new(terrain.Width, terrain.Height, terrain.Vertices);
        // Live drags can move control points in place between scene invalidations.
        if (_curveWires.TryGetValue(terrain, out var cached) &&
            cached.Width == terrain.Width && cached.Height == terrain.Height &&
            cached.Controls.AsSpan().SequenceEqual(terrain.Vertices))
            return cached.Wire;

        MapTerrain surface = terrain.GetSurface();
        var wire = new TerrainWireframe(surface.Width, surface.Height, surface.Vertices);
        _curveWires[terrain] = (terrain.Width, terrain.Height, (Vector3[])terrain.Vertices.Clone(), wire);
        return wire;
    }

    private void DrawUnchangedBrush(DrawingContext context, MapBrush brush)
    {
        if (!_brushPreviewWires.TryGetValue(brush, out var wires))
        {
            wires = [];
            var runs = new List<(Pen Pen, List<MapPolygon> Polygons)>();
            foreach (MapPolygon polygon in brush.GetPolygons())
            {
                Pen pen = BrushOutlinePen(polygon);
                if (runs.Count == 0 || !ReferenceEquals(runs[^1].Pen, pen))
                    runs.Add((pen, []));
                runs[^1].Polygons.Add(polygon);
            }
            foreach (var run in runs)
            {
                var geometry = new StreamGeometry();
                using (StreamGeometryContext path = geometry.Open())
                    foreach (MapPolygon polygon in run.Polygons)
                    {
                        if (polygon.Vertices.Length < 2) continue;
                        path.BeginFigure(_projection.ToScreen(polygon.Vertices[0]), false);
                        for (int index = 1; index < polygon.Vertices.Length; index++)
                            path.LineTo(_projection.ToScreen(polygon.Vertices[index]));
                        path.EndFigure(true);
                    }
                wires.Add((run.Pen, geometry));
            }
            _brushPreviewWires.Add(brush, wires);
        }
        foreach (var wire in wires) context.DrawGeometry(null, wire.Pen, wire.Geometry);
    }

    private static Pen BrushOutlinePen(MapPolygon polygon) =>
        ClipBrushMaterial.IsLadder(polygon.Face.Material) ? LadderBrushPen :
        ClipBrushMaterial.IsPlayerClip(polygon.Face.Material) ? ClipBrushPen : BrushPen;

    private void DrawTerrain(DrawingContext context, TerrainWireframe terrain, bool selected, bool showPoints)
    {
        Pen pen = selected ? SelectedPen : TerrainPen;
        for (int x = 0; x < terrain.Width; x++)
        for (int y = 0; y < terrain.Height; y++)
        {
            int index = x * terrain.Height + y;
            Point p = _projection.ToScreen(terrain.Vertices[index]);
            if (x + 1 < terrain.Width)
                context.DrawLine(pen, p, _projection.ToScreen(terrain.Vertices[index + terrain.Height]));
            if (y + 1 < terrain.Height)
                context.DrawLine(pen, p, _projection.ToScreen(terrain.Vertices[index + 1]));
            if (selected && showPoints)
                context.DrawRectangle(SelectionBrush, null, new Rect(p.X - 2, p.Y - 2, 4, 4));
        }
    }

    private void DrawSelection(DrawingContext context, EditorSession session, Vector3 min, Vector3 max)
    {
        Rect rect = _projection.ScreenBounds(min, max);
        context.DrawRectangle(null, new Pen(SelectionBrush, 1, DashStyle.Dash), rect);
        if (session.Tool is not (EditorTool.Select or EditorTool.Vertex) || !session.CanTransformSelection) return;
        if (session.Tool == EditorTool.Select && session.TransformMode == TransformMode.Move && session.Selection.Count == 1 && session.Selection.Active is MapBrush)
            foreach (Point point in OrthographicGeometry.Corners(rect))
                context.DrawRectangle(BackgroundBrush, SelectedPen, new Rect(point.X - 3.5, point.Y - 3.5, 7, 7));
        Point center = rect.Center;
        if (session.TransformMode == TransformMode.Rotate)
            context.DrawEllipse(null, SelectedPen, center, OrthographicTransform.RotationRadius, OrthographicTransform.RotationRadius);
        else
        {
            Point right = center + new Vector(OrthographicTransform.AxisLength, 0);
            Point up = center - new Vector(0, OrthographicTransform.AxisLength);
            context.DrawLine(HorizontalAxisPen, center, right);
            context.DrawLine(VerticalAxisPen, center, up);
            if (session.TransformMode == TransformMode.Scale)
            {
                context.DrawRectangle(HorizontalAxisPen.Brush, null, new Rect(right.X - 4, right.Y - 4, 8, 8));
                context.DrawRectangle(VerticalAxisPen.Brush, null, new Rect(up.X - 4, up.Y - 4, 8, 8));
            }
            else
            {
                DrawPolygon(context, [right, right + new Vector(-8, -4), right + new Vector(-8, 4)], HorizontalAxisPen.Brush, null);
                DrawPolygon(context, [up, up + new Vector(-4, 8), up + new Vector(4, 8)], VerticalAxisPen.Brush, null);
            }
            context.DrawRectangle(SelectionBrush, null, new Rect(center.X - 3, center.Y - 3, 6, 6));
        }
        Vector2 size = _projection.Project(max - min);
        DrawText(context, FormattableString.Invariant($"{size.X:G5} × {size.Y:G5}"),
            new Point(rect.Left, rect.Bottom + 7), SelectionBrush);
    }

    private void DrawVertices(DrawingContext context, EditorSession session)
    {
        foreach (OrthographicSelection.VertexHandle handle in OrthographicSelection.GetVertexHandles(session, _projection))
        {
            Point point = _projection.ToScreen(handle.Position);
            IBrush fill = handle.Vertices.All(session.Selection.Contains) ? SelectionBrush : BackgroundBrush;
            if (handle.IsEdge) context.DrawEllipse(fill, SelectedPen, point, 3, 3);
            else context.DrawRectangle(fill, SelectedPen, new Rect(point.X - 3.5, point.Y - 3.5, 7, 7));
        }
    }

    private void DrawClip(DrawingContext context, EditorSession session, OrthographicGestures gestures)
    {
        Point start = _projection.ToScreen(gestures.ClipStart), end = _projection.ToScreen(gestures.ClipEnd);
        context.DrawLine(SelectedPen, start, end);
        context.DrawEllipse(SelectionBrush, null, start, 3, 3);
        context.DrawEllipse(SelectionBrush, null, end, 3, 3);
        Vector2 edge = gestures.ClipEnd - gestures.ClipStart;
        if (edge.LengthSquared() > 0.0001f)
        {
            Vector2 left = Vector2.Normalize(new Vector2(-edge.Y, edge.X));
            Point center = _projection.ToScreen((gestures.ClipStart + gestures.ClipEnd) / 2);
            Vector direction = new(left.X * 18, -left.Y * 18);
            if (session.ClipMode != ClipMode.KeepBack) context.DrawLine(SelectedPen, center, center + direction);
            if (session.ClipMode != ClipMode.KeepFront) context.DrawLine(SelectedPen, center, center - direction);
            DrawText(context, "Preview · Enter: apply · Esc: cancel", end + new Vector(8, 8), SelectionBrush);
        }
    }

    private void DrawTargets(DrawingContext context, EditorScene scene, bool vehiclePreview)
    {
        foreach (MapEntity source in scene.Document.Entities)
        {
            if (vehiclePreview && VehiclePathPreview.IsNode(source)) continue;
            foreach (MapEntity target in scene.ResolveTargets(source))
                DrawArrow(context, _projection.ToScreen(EditorSession.EntityOrigin(source)),
                    _projection.ToScreen(EditorSession.EntityOrigin(target)), TargetPen);
        }
    }

    private void DrawVehiclePath(DrawingContext context, MapDocument document, MapEntity selectedEntity)
    {
        var preview = new VehiclePathPreview(document);
        if (preview.Find(selectedEntity) is not { } selected) return;
        HashSet<VehiclePathPreview.Node> connected = preview.ConnectedTo(selected);
        foreach (VehiclePathPreview.Node node in connected)
        {
            if (!node.HasPosition) continue;
            Point position = _projection.ToScreen(node.Position);
            if (node.Next is { HasPosition: true } next && connected.Contains(next))
                DrawArrow(context, position, _projection.ToScreen(next.Position),
                    node.Cycle && next.Cycle ? VehicleCyclePen : VehiclePathPen);
            if (node.Cycle)
                context.DrawEllipse(null, VehicleCyclePen, position, 8, 8);
            if (node.Warnings.Count > 0)
            {
                context.DrawEllipse(null, VehicleIssuePen, position, 11, 11);
                DrawText(context, "!", position + new Vector(9, -18), VehicleIssueBrush);
            }
        }

        if (!selected.HasPosition) return;
        Point origin = _projection.ToScreen(selected.Position);
        if (selected.Heading is { } heading)
            DrawArrow(context, origin, _projection.ToScreen(selected.Position + heading * 40), VehicleHeadingPen);
        IReadOnlyList<(Vector3 Start, Vector3 End)> lookahead = preview.LookaheadSegments(selected);
        foreach (var segment in lookahead)
            context.DrawLine(VehicleLookaheadPen, _projection.ToScreen(segment.Start), _projection.ToScreen(segment.End));
        if (lookahead.Count > 0)
        {
            Point end = _projection.ToScreen(lookahead[^1].End);
            context.DrawEllipse(null, VehicleLookaheadPen, end, 5, 5);
            DrawText(context, "lookahead", end + new Vector(7, 4), VehicleLookaheadBrush);
        }
        if (selected.SpeedMph is { } speed)
            DrawText(context, FormattableString.Invariant($"{speed:G4} mph"), origin + new Vector(13, -5), VehiclePathBrush);
    }

    private static void DrawArrow(DrawingContext context, Point start, Point end, Pen pen)
    {
        Vector delta = end - start;
        if (delta.Length < 0.001) return;
        context.DrawLine(pen, start, end);
        Vector direction = delta / delta.Length;
        Vector side = new(-direction.Y, direction.X);
        Point back = end - direction * Math.Min(8, delta.Length * 0.3);
        context.DrawLine(pen, end, back + side * 3);
        context.DrawLine(pen, end, back - side * 3);
    }

    private void DrawCreation(DrawingContext context, EditorSession session, OrthographicGestures gestures)
    {
        Rect rect = OrthographicGeometry.Rectangle(_projection.ToScreen(gestures.StartWorld), _projection.ToScreen(gestures.CurrentWorld));
        context.DrawRectangle(SelectionFill, SelectedPen, rect);
        if (gestures.IsCreatingTerrain)
        {
            int count = Math.Clamp(session.TerrainVertices, 2, 16);
            for (int i = 1; i < count - 1; i++)
            {
                double x = rect.Left + rect.Width * i / (count - 1);
                double y = rect.Top + rect.Height * i / (count - 1);
                context.DrawLine(TerrainPen, new Point(x, rect.Top), new Point(x, rect.Bottom));
                context.DrawLine(TerrainPen, new Point(rect.Left, y), new Point(rect.Right, y));
            }
        }
        Vector2 size = Vector2.Abs(gestures.CurrentWorld - gestures.StartWorld);
        DrawText(context, FormattableString.Invariant($"{size.X:G5} × {size.Y:G5}"),
            new Point(rect.Left, rect.Bottom + 7), SelectionBrush);
    }

    private Pen HorizontalAxisPen => _projection.Plane == OrthoPlane.Side ? YAxisPen : XAxisPen;
    private Pen VerticalAxisPen => _projection.Plane == OrthoPlane.Top ? YAxisPen : ZAxisPen;
    private static IBrush Brush(string color) => new SolidColorBrush(Color.Parse(color));

    private void DrawEntityLabels(DrawingContext context,
        List<(string Text, Point Position, IBrush Brush, bool Priority)> labels)
    {
        var occupied = new List<Rect>();
        Rect viewport = new(_projection.Size);
        foreach (var label in labels.OrderByDescending(label => label.Priority))
        {
            var text = new FormattedText(label.Text, CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, Typeface.Default, 11, label.Brush);
            Rect bounds = new(label.Position, new Size(text.Width + 6, text.Height + 4));
            if (!viewport.Intersects(bounds)) continue;
            if (LabelMode == EntityLabelMode.Auto && !label.Priority && occupied.Any(area => area.Intersects(bounds)))
                continue;
            occupied.Add(bounds);
            if (label.Priority) context.DrawRectangle(BackgroundBrush, null, bounds.Inflate(2), 3, 3);
            context.DrawText(text, label.Position);
        }
    }

    private static void DrawText(DrawingContext context, string text, Point position, IBrush brush, double size = 11) =>
        context.DrawText(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            Typeface.Default, size, brush), position);

    private static void DrawPolygon(DrawingContext context, Point[] points, IBrush? fill, Pen? pen)
    {
        if (points.Length < 2) return;
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(points[0], fill is not null);
            for (int i = 1; i < points.Length; i++) path.LineTo(points[i]);
            path.EndFigure(true);
        }
        context.DrawGeometry(fill, pen, geometry);
    }
}
