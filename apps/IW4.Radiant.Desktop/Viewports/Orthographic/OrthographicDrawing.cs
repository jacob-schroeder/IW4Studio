using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Materials;
using IW4.Radiant.Desktop.Rendering;
using SkiaSharp;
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
    private static readonly Color TerrainColor = Color.Parse("#84988B");
    private const double TerrainWireWidth = 1;
    private static readonly Pen TerrainPen = new(new SolidColorBrush(TerrainColor), TerrainWireWidth);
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
    private readonly Action _invalidateVisual;
    private readonly ImmutablePen _terrainFallbackPen;
    private readonly Dictionary<(string Text, IBrush Ink), FormattedText> _entityLabelText = [];
    private readonly List<(MapEntity Entity, Rect Bounds, Point Origin)> _hoverTargets = [];
    private bool _hoverTargetsReady;
    private MapEntity? _hovered;
    private MapDocument? _modelWireDocument;
    private long _modelWirePreviewRevision;
    private OrthoPlane _modelWirePlane;
    private readonly Dictionary<MapEntity, ModelWireframe> _modelWires =
        new(ReferenceEqualityComparer.Instance);
    private readonly List<ModelWireframe> _selectedModelWires = [];
    private MapDocument? _brushWireDocument;
    private OrthoPlane _brushWirePlane;
    private readonly Dictionary<MapBrush, (IReadOnlyList<MapPolygon> Polygons,
        List<(Pen Pen, StreamGeometry Geometry)> Wires)> _brushWires =
        new(ReferenceEqualityComparer.Instance);
    private Matrix _wireTransform;
    private double _wirePenZoom;
    private Pen _brushWirePen = BrushPen;
    private Pen _clipBrushWirePen = ClipBrushPen;
    private Pen _ladderBrushWirePen = LadderBrushPen;
    private Pen _entityWirePen = EntityPen;
    private Pen _selectedWirePen = SelectedPen;
    private MapDocument? _terrainWireDocument;
    private OrthoPlane _terrainWirePlane;
    private Size _terrainWireSize;
    private double _terrainWireZoom;
    private double _terrainWireScaling;
    private Point _terrainWireOrigin;
    private Vector _terrainWirePadding;
    private Size _terrainWireImageSize;
    private HashSet<MapTerrain>? _terrainWireSelection;
    private (TerrainWireSource[] Sources, Vector3[] Vertices)? _terrainWireSources;
    private bool _terrainContentNeedsValidation;
    private readonly List<(Bitmap? Image, MapTerrain[]? LiveTerrains)> _terrainWires = [];
    private readonly List<(TerrainNavigationChunk? Chunk, MapTerrain? SelectedTerrain)> _terrainNavigationWires = [];
    private CancellationTokenSource? _terrainRasterCancellation;
    private Task<TerrainRasterPixels?>? _terrainRasterTask;
    private TerrainRasterKey? _terrainRasterDesired;
    private TerrainRasterKey? _terrainRasterFailed;
    private long _terrainContentVersion;
    private double _terrainLastRenderScaling;
    private bool _terrainNavigationActive;

    private readonly record struct TerrainWireframe(int Width, int Height, Vector3[] Vertices);
    private readonly record struct TerrainWireSource(bool IsCurve, int Width, int Height, int VertexCount);
    private readonly record struct TerrainSegmentKey(long AX, long AY, long BX, long BY);
    private readonly record struct TerrainRasterKey(long ContentVersion, OrthoPlane Plane, Size Size,
        double Zoom, Point Origin, double Scaling);
    private readonly record struct TerrainRasterChunk(SKPoint[] Segments, Rect Bounds);
    private sealed record TerrainRasterRun(TerrainRasterChunk[]? Chunks, MapTerrain? SelectedTerrain);
    private sealed record TerrainRasterPixels(int Width, int Height, Vector Padding,
        (SKBitmap? Bitmap, MapTerrain? SelectedTerrain)[] Runs);

    private sealed class TerrainNavigationChunk(SKPoint[] segments, Rect bounds)
    {
        private int _firstBucket = int.MinValue, _secondBucket = int.MinValue;
        private SKPoint[]? _firstLevel, _secondLevel;

        internal Rect Bounds => bounds;
        internal SKPoint[] OriginalSegments => segments;

        internal SKPoint[] Segments(double deviceZoom)
        {
            if (!double.IsFinite(deviceZoom) || deviceZoom <= 0 || deviceZoom >= 2) return segments;
            int bucket = (int)Math.Ceiling(Math.Log2(deviceZoom));
            if (bucket == _firstBucket && _firstLevel is { } first) return first;
            if (bucket == _secondBucket && _secondLevel is { } second) return second;
            double quantum = 0.5 / Math.Pow(2, bucket);
            var indexes = new Dictionary<TerrainSegmentKey, int>();
            var representatives = new List<(SKPoint A, SKPoint B, float LengthSquared)>();
            for (int index = 0; index < segments.Length; index += 2)
            {
                SKPoint a = segments[index], b = segments[index + 1];
                float dx = b.X - a.X, dy = b.Y - a.Y;
                float lengthSquared = dx * dx + dy * dy;
                if (lengthSquared == 0) continue;
                long ax = (long)Math.Round(a.X / quantum), ay = (long)Math.Round(a.Y / quantum);
                long bx = (long)Math.Round(b.X / quantum), by = (long)Math.Round(b.Y / quantum);
                if (ax > bx || ax == bx && ay > by) (ax, ay, bx, by) = (bx, by, ax, ay);
                var key = new TerrainSegmentKey(ax, ay, bx, by);
                if (indexes.TryGetValue(key, out int existing))
                {
                    if (lengthSquared > representatives[existing].LengthSquared)
                        representatives[existing] = (a, b, lengthSquared);
                }
                else
                {
                    indexes.Add(key, representatives.Count);
                    representatives.Add((a, b, lengthSquared));
                }
            }
            var level = new SKPoint[representatives.Count * 2];
            for (int index = 0; index < representatives.Count; index++)
            {
                level[index * 2] = representatives[index].A;
                level[index * 2 + 1] = representatives[index].B;
            }
            _secondBucket = _firstBucket;
            _secondLevel = _firstLevel;
            _firstBucket = bucket;
            _firstLevel = level;
            return level;
        }
    }
    private sealed class ModelWireframe((Vector3 Min, Vector3 Max) enclosing)
    {
        internal (Vector3 Min, Vector3 Max) Enclosing { get; } = enclosing;
        internal (Vector3 Min, Vector3 Max)? Bounds { get; set; }
        internal StreamGeometry? Geometry { get; set; }
    }

    internal OrthographicDrawing(OrthographicProjection projection, Action invalidateVisual)
    {
        _projection = projection;
        _invalidateVisual = invalidateVisual;
        _terrainFallbackPen = TerrainPen.ToImmutable();
    }
    internal void InvalidateTerrainWires()
    {
        _terrainContentVersion++;
        _terrainRasterDesired = null;
        _terrainRasterFailed = null;
        _terrainRasterCancellation?.Cancel();
        ClearTerrainImages();
        _terrainWireDocument = null;
        _terrainWireSelection = null;
        _terrainWireSources = null;
        _terrainContentNeedsValidation = false;
        _terrainNavigationWires.Clear();
    }
    private void ClearTerrainImages()
    {
        foreach (var wire in _terrainWires) wire.Image?.Dispose();
        _terrainWires.Clear();
    }
    internal void SceneContentChanged()
    {
        _terrainContentNeedsValidation = true;
        _brushWires.Clear();
        _entityLabelText.Clear();
    }

    internal LeakPath? LeakPath { get; set; }
    internal int LeakPointIndex { get; set; }
    internal EntityLabelMode LabelMode { get; set; }
    internal bool HoverChanged(Point point) => LabelMode != EntityLabelMode.Selected &&
        (!_hoverTargetsReady || !ReferenceEquals(_hovered, HoveredAt(point)));

    private MapEntity? HoveredAt(Point point)
    {
        MapEntity? nearest = null;
        double best = double.PositiveInfinity;
        foreach (var target in _hoverTargets)
        {
            if (!target.Bounds.Contains(point)) continue;
            Vector offset = target.Origin - point;
            double distance = offset.SquaredLength;
            if (distance >= best) continue;
            best = distance;
            nearest = target.Entity;
        }
        return nearest;
    }

    internal void Draw(DrawingContext context, EditorSession? session, OrthographicGestures gestures, bool focused,
        double renderScaling, bool terrainNavigationActive)
    {
        context.DrawRectangle(BackgroundBrush, null, new Rect(_projection.Size));
        DrawGrid(context, session?.GridSize ?? 16);
        _hoverTargets.Clear();
        _hoverTargetsReady = false;
        _hovered = null;
        if (session is not null)
        {
            EditorScene scene = session.Scene;
            MapDocument document = scene.Document;
            bool transformPreview = session.DeferPreviewLighting;
            PrepareBrushWires(document);
            var selectedObjects = scene.Selection.WholeObjects();
            var selectedBrushes = scene.Selection.Items.Select(EditorSelection.Owner).OfType<MapBrush>().ToHashSet();
            Rect viewport = new(_projection.Size);
            using (context.PushTransform(_wireTransform))
            {
                foreach (var brush in document.Brushes)
                {
                    var brushBounds = brush.GetBounds();
                    if (!viewport.Intersects(_projection.ScreenBounds(brushBounds.Min, brushBounds.Max).Inflate(2))) continue;
                    bool selected = selectedObjects.Contains(brush);
                    if (!selected && !selectedBrushes.Contains(brush))
                    {
                        DrawUnchangedBrush(context, brush);
                        continue;
                    }
                    IReadOnlyList<MapPolygon> polygons = brush.GetPolygons();
                    if (selected)
                        DrawPolygon(context, OrthographicGeometry.ConvexHull(polygons.SelectMany(p => p.Vertices).Select(WirePoint)),
                            SelectionFill, null);
                    foreach (var polygon in polygons)
                    {
                        bool faceSelected = scene.Selection.Contains(new BrushFaceSelection(brush, polygon.Face));
                        DrawPolygon(context, polygon.Vertices.Select(WirePoint).ToArray(), faceSelected ? SelectionFill : null,
                            selected || faceSelected ? _selectedWirePen : BrushWirePen(BrushOutlinePen(polygon)));
                    }
                }
            }
            DrawTerrainWires(context, document, scene.Selection, selectedObjects, renderScaling, terrainNavigationActive);
            DrawModelWireframes(context, scene, transformPreview);
            var labels = new List<(string Text, Point Position, IBrush Brush, bool Priority)>();
            if (gestures.PointerInside && !gestures.IsActive && LabelMode != EntityLabelMode.Selected)
            {
                foreach (MapEntity entity in scene.Document.Entities.Where(PointEntityGeometry.IsPointEntity))
                {
                    if (!scene.CanSelect(entity) || scene.Bounds(entity) is not { } hoverBounds) continue;
                    Rect hitBox = _projection.ScreenBounds(hoverBounds.Min, hoverBounds.Max).Inflate(5);
                    if (viewport.Intersects(hitBox))
                        _hoverTargets.Add((entity, hitBox, _projection.ToScreen(EditorSession.EntityOrigin(entity))));
                }
                _hoverTargetsReady = true;
                _hovered = HoveredAt(gestures.CursorScreen);
            }
            foreach (var entity in scene.Document.Entities.Where(PointEntityGeometry.IsPointEntity))
            {
                Vector3 origin = EditorSession.EntityOrigin(entity);
                bool selected = scene.Selection.Contains(entity);
                bool priorityLabel = selected || ReferenceEquals(entity, _hovered);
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
                if (showLabel) labels.Add((NavigationEditing.IsNode(entity) ? entity.Properties["nav_id"] :
                    isSoundMarker ? "Sound" : isFxMarker ? "FX" : entity.ClassName,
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
            if (session.Selection.Active is MapEntity selectedNavigation && NavigationEditing.IsNode(selectedNavigation))
                DrawNavigationLinks(context, scene.Document, selectedNavigation);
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
            _brushWires.Clear();
            _brushWireDocument = null;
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
        if (!ReferenceEquals(_modelWireDocument, document) ||
            !transformPreview && _modelWirePreviewRevision != scene.ModelPreviewRevision ||
            _modelWirePlane != _projection.Plane)
        {
            _modelWireDocument = document;
            _modelWirePreviewRevision = scene.ModelPreviewRevision;
            _modelWirePlane = _projection.Plane;
            _modelWires.Clear();
        }
        _selectedModelWires.Clear();
        Rect viewport = new(_projection.Size);
        using (context.PushTransform(_wireTransform))
        {
            foreach (MapEntity entity in document.Entities.Where(XModelGeometry.IsModel))
            {
                bool isSelected = scene.Selection.Contains(entity);
                if (transformPreview && isSelected) continue;
                if (!_modelWires.TryGetValue(entity, out ModelWireframe? wire))
                {
                    if (scene.PreviewModelForEntity(entity) is not { } model || model.Document.Vertices.Count == 0) continue;
                    wire = new ModelWireframe(XModelGeometry.EnclosingBounds(entity, model));
                    _modelWires.Add(entity, wire);
                }
                if (!viewport.Intersects(_projection.ScreenBounds(wire.Enclosing.Min, wire.Enclosing.Max))) continue;
                if (wire.Bounds is not { } bounds)
                {
                    if (scene.PreviewModelForEntity(entity) is not { } model) continue;
                    bounds = XModelGeometry.Bounds(entity, model);
                    wire.Bounds = bounds;
                }
                Rect screenBounds = _projection.ScreenBounds(bounds.Min, bounds.Max);
                if (!viewport.Intersects(screenBounds)) continue;
                if (isSelected)
                {
                    _selectedModelWires.Add(wire);
                    EnsureModelGeometry(scene, entity, wire);
                }
                else if (Math.Max(screenBounds.Width, screenBounds.Height) < 72)
                    context.DrawRectangle(null, _entityWirePen,
                        OrthographicGeometry.Rectangle(WirePoint(bounds.Min), WirePoint(bounds.Max)));
                else
                {
                    EnsureModelGeometry(scene, entity, wire);
                    if (wire.Geometry is { } geometry)
                        context.DrawGeometry(null, _entityWirePen, geometry);
                }
            }
            foreach (ModelWireframe wire in _selectedModelWires)
                if (wire.Geometry is { } geometry)
                    context.DrawGeometry(null, _selectedWirePen, geometry);
        }
        if (transformPreview)
            foreach (MapEntity entity in scene.Selection.Items.OfType<MapEntity>().Where(XModelGeometry.IsModel))
                if (scene.PreviewModelForEntity(entity) is { } model)
                {
                    var bounds = XModelGeometry.Bounds(entity, model);
                    context.DrawRectangle(null, SelectedPen, _projection.ScreenBounds(bounds.Min, bounds.Max));
                }
    }

    private void EnsureModelGeometry(EditorScene scene, MapEntity entity, ModelWireframe wire)
    {
        if (wire.Geometry is not null || scene.PreviewModelForEntity(entity) is not { } model) return;
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
            foreach (var triangle in XModelGeometry.GetTriangles(entity, model))
            {
                path.BeginFigure(WirePoint(triangle.A.Position), false);
                path.LineTo(WirePoint(triangle.B.Position));
                path.LineTo(WirePoint(triangle.C.Position));
                path.EndFigure(true);
            }
        wire.Geometry = geometry;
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
        MapTerrain surface = terrain.GetPickingSurface();
        return new(surface.Width, surface.Height, surface.Vertices);
    }

    private void DrawTerrainWires(DrawingContext context, MapDocument document, EditorSelection selection,
        IReadOnlySet<object> selectedObjects, double renderScaling, bool navigationActive)
    {
        _terrainLastRenderScaling = renderScaling;
        _terrainNavigationActive = navigationActive;
        HashSet<MapTerrain> selectedTerrains = selectedObjects.OfType<MapTerrain>()
            .Concat(selection.Items.Select(EditorSelection.Owner).OfType<MapTerrain>()).ToHashSet();
        Point origin = _projection.ToScreen(Vector2.Zero);
        if ((_terrainContentNeedsValidation || !ReferenceEquals(_terrainWireDocument, document)) &&
            _terrainWireSelection is { Count: 0 } && selectedTerrains.Count == 0 &&
            TerrainSourcesMatch(document))
        {
            _terrainWireDocument = document;
            _terrainContentNeedsValidation = false;
        }
        if (_terrainContentNeedsValidation || !ReferenceEquals(_terrainWireDocument, document) ||
            _terrainWirePlane != _projection.Plane || _terrainWireSelection is null ||
            !_terrainWireSelection.SetEquals(selectedTerrains))
        {
            InvalidateTerrainWires();
            _terrainWireDocument = document;
            _terrainWirePlane = _projection.Plane;
            _terrainWireSelection = selectedTerrains;
            MapTerrain[] terrains = document.Terrains.ToArray();
            BuildTerrainNavigationWires(terrains, selectedTerrains);
            if (selectedTerrains.Count == 0) _terrainWireSources = CaptureTerrainSources(terrains);
        }
        if (navigationActive)
        {
            _terrainRasterDesired = null;
            _terrainRasterCancellation?.Cancel();
        }
        Point exactOrigin = origin;
        bool exactImage = !navigationActive && TryExactTerrainImage(origin, renderScaling, out exactOrigin);
        if (!navigationActive && !exactImage)
            RequestTerrainRaster(renderScaling, origin);

        if (!navigationActive && _terrainRasterFailed is { } failed &&
            SameTerrainRasterKey(failed, CurrentTerrainRasterKey(renderScaling, origin)))
        {
            DrawTerrainNavigationWires(context, selectedObjects, origin, renderScaling, exact: true);
            return;
        }

        bool useImage = exactImage || _terrainWires.Any(wire => wire.Image is not null) &&
            CanProjectTerrainImage(origin, renderScaling);
        if (!useImage)
        {
            DrawTerrainNavigationWires(context, selectedObjects, origin, renderScaling);
            return;
        }
        foreach (var wire in _terrainWires)
        {
            if (wire.Image is { } image)
                context.DrawImage(image, new Rect(new Size(image.PixelSize.Width, image.PixelSize.Height)),
                    TerrainImageDestination(exactImage ? exactOrigin : origin,
                        exactImage ? 1 : _projection.Zoom / _terrainWireZoom));
            else if (wire.LiveTerrains is { } terrains)
                foreach (MapTerrain terrain in terrains)
                    DrawTerrain(context, WireframeFor(terrain), selectedObjects.Contains(terrain), !terrain.IsCurve);
        }
    }

    private TerrainRasterKey CurrentTerrainRasterKey(double renderScaling, Point origin) =>
        new(_terrainContentVersion, _projection.Plane, _projection.Size, _projection.Zoom, origin, renderScaling);

    internal void FinishNavigation()
    {
        if (!_terrainNavigationActive) return;
        _terrainNavigationActive = false;
        if (_terrainContentNeedsValidation || _terrainWireDocument is null)
        {
            _invalidateVisual();
            return;
        }

        // The moving frame is already on screen. Redraw when the full-detail image is ready.
        Point origin = _projection.ToScreen(Vector2.Zero);
        if (TryExactTerrainImage(origin, _terrainLastRenderScaling, out _))
        {
            if (!CanProjectTerrainImage(origin, _terrainLastRenderScaling)) _invalidateVisual();
            return;
        }
        RequestTerrainRaster(_terrainLastRenderScaling, origin);
        if (_terrainRasterFailed is not null) _invalidateVisual();
    }

    private static bool SameTerrainRasterKey(TerrainRasterKey left, TerrainRasterKey right) =>
        left.ContentVersion == right.ContentVersion && left.Plane == right.Plane && left.Size == right.Size &&
        left.Scaling == right.Scaling &&
        Math.Abs(left.Zoom / right.Zoom - 1) * Math.Max(left.Size.Width, left.Size.Height) * left.Scaling < 0.01 &&
        Math.Abs(left.Origin.X - right.Origin.X) * left.Scaling < 0.01 &&
        Math.Abs(left.Origin.Y - right.Origin.Y) * left.Scaling < 0.01;

    private void RequestTerrainRaster(double renderScaling, Point origin)
    {
        TerrainRasterKey key = CurrentTerrainRasterKey(renderScaling, origin);
        if (_terrainRasterFailed is { } failed && SameTerrainRasterKey(failed, key)) return;
        if (_terrainRasterTask is not null && _terrainRasterDesired is { } desired &&
            SameTerrainRasterKey(desired, key)) return;
        _terrainRasterDesired = key;
        _terrainRasterFailed = null;
        _terrainRasterCancellation?.Cancel();
        if (_terrainRasterTask is not null) return;

        var runs = new List<TerrainRasterRun>();
        var chunks = new List<TerrainRasterChunk>();
        foreach (var wire in _terrainNavigationWires)
        {
            if (wire.Chunk is { } chunk)
                chunks.Add(new TerrainRasterChunk(chunk.OriginalSegments, chunk.Bounds));
            else if (wire.SelectedTerrain is { } terrain)
            {
                if (chunks.Count > 0) { runs.Add(new TerrainRasterRun(chunks.ToArray(), null)); chunks.Clear(); }
                runs.Add(new TerrainRasterRun(null, terrain));
            }
        }
        if (chunks.Count > 0) runs.Add(new TerrainRasterRun(chunks.ToArray(), null));
        int staticRuns = runs.Count(run => run.Chunks is not null);
        if (staticRuns == 0)
        {
            _terrainRasterFailed = key;
            ClearTerrainImages();
            return;
        }
        bool validScale = renderScaling > 0 && double.IsFinite(renderScaling);
        int viewportWidth = validScale ? (int)Math.Round(_projection.Size.Width * renderScaling) : 0;
        int viewportHeight = validScale ? (int)Math.Round(_projection.Size.Height * renderScaling) : 0;
        int width = validScale ? (int)Math.Ceiling(_projection.Size.Width * renderScaling * 1.5) : 0;
        int height = validScale ? (int)Math.Ceiling(_projection.Size.Height * renderScaling * 1.5) : 0;
        if ((long)width * height * staticRuns > 8_000_000)
        {
            width = validScale ? (int)Math.Ceiling(_projection.Size.Width * renderScaling) : 0;
            height = validScale ? (int)Math.Ceiling(_projection.Size.Height * renderScaling) : 0;
        }
        if (!validScale || width <= 0 || height <= 0 || staticRuns > 2 ||
            (long)width * height * staticRuns > 8_000_000)
        {
            _terrainRasterFailed = key;
            ClearTerrainImages();
            return;
        }
        Vector padding = new((width - viewportWidth) / 2 / renderScaling,
            (height - viewportHeight) / 2 / renderScaling);
        var cancellation = new CancellationTokenSource();
        _terrainRasterCancellation = cancellation;
        TerrainRasterRun[] snapshot = runs.ToArray();
        _terrainRasterTask = Task.Run(() => RasterizeTerrain(snapshot, width, height, padding,
            key.Origin, key.Zoom, key.Scaling, cancellation.Token));
        Task<TerrainRasterPixels?> task = _terrainRasterTask;
        _ = task.ContinueWith(completed => Dispatcher.UIThread.Post(() =>
            CompleteTerrainRaster(key, completed)), TaskScheduler.Default);
    }

    private static TerrainRasterPixels? RasterizeTerrain(TerrainRasterRun[] runs, int width, int height,
        Vector padding, Point origin, double zoom, double scaling, CancellationToken cancellation)
    {
        var output = new (SKBitmap? Bitmap, MapTerrain? SelectedTerrain)[runs.Length];
        using var paint = new SKPaint
        {
            Color = new SKColor(TerrainColor.R, TerrainColor.G, TerrainColor.B),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)(TerrainWireWidth * scaling),
            StrokeCap = SKStrokeCap.Butt,
            StrokeJoin = SKStrokeJoin.Miter
        };
        try
        {
            for (int index = 0; index < runs.Length; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                TerrainRasterRun run = runs[index];
                if (run.Chunks is not { } source)
                {
                    output[index] = (null, run.SelectedTerrain);
                    continue;
                }
                var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
                output[index] = (bitmap, null);
                using var canvas = new SKCanvas(bitmap);
                canvas.Clear(SKColors.Transparent);
                foreach (TerrainRasterChunk chunk in source)
                {
                    cancellation.ThrowIfCancellationRequested();
                    Rect bounds = chunk.Bounds;
                    double left = (origin.X + padding.X + bounds.Left * zoom) * scaling;
                    double top = (origin.Y + padding.Y + bounds.Top * zoom) * scaling;
                    double right = (origin.X + padding.X + bounds.Right * zoom) * scaling;
                    double bottom = (origin.Y + padding.Y + bounds.Bottom * zoom) * scaling;
                    if (right < -2 || bottom < -2 || left > width + 2 || top > height + 2) continue;
                    SKPoint[] points = chunk.Segments;
                    var devicePoints = new SKPoint[points.Length];
                    for (int point = 0; point < points.Length; point++)
                        devicePoints[point] = new SKPoint(
                            (float)((origin.X + padding.X + points[point].X * zoom) * scaling),
                            (float)((origin.Y + padding.Y + points[point].Y * zoom) * scaling));
                    canvas.DrawPoints(SKPointMode.Lines, devicePoints, paint);
                }
            }
            return new TerrainRasterPixels(width, height, padding, output);
        }
        catch
        {
            foreach (var run in output) run.Bitmap?.Dispose();
            throw;
        }
    }

    private void CompleteTerrainRaster(TerrainRasterKey key, Task<TerrainRasterPixels?> task)
    {
        if (!ReferenceEquals(_terrainRasterTask, task)) return;
        _terrainRasterTask = null;
        _terrainRasterCancellation?.Dispose();
        _terrainRasterCancellation = null;
        bool current = _terrainRasterDesired is { } desired && SameTerrainRasterKey(desired, key) &&
            !_terrainNavigationActive && !_terrainContentNeedsValidation && SameTerrainRasterKey(key,
                CurrentTerrainRasterKey(_terrainLastRenderScaling, _projection.ToScreen(Vector2.Zero)));
        TerrainRasterPixels? result = task.Status == TaskStatus.RanToCompletion ? task.Result : null;
        if (current && result is not null)
        {
            try
            {
                ClearTerrainImages();
                _terrainWireSize = key.Size;
                _terrainWireZoom = key.Zoom;
                _terrainWireScaling = key.Scaling;
                _terrainWireOrigin = key.Origin;
                _terrainWirePadding = result.Padding;
                _terrainWireImageSize = new Size(result.Width / key.Scaling, result.Height / key.Scaling);
                foreach (var run in result.Runs)
                {
                    if (run.Bitmap is not { } bitmap)
                    {
                        if (run.SelectedTerrain is { } selected) _terrainWires.Add((null, [selected]));
                        continue;
                    }
                    var image = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul,
                        bitmap.GetPixels(), new PixelSize(result.Width, result.Height),
                        new Vector(key.Scaling * 96, key.Scaling * 96), bitmap.RowBytes);
                    _terrainWires.Add((image, null));
                }
                _terrainRasterDesired = null;
                _terrainRasterFailed = null;
                _invalidateVisual();
            }
            catch
            {
                ClearTerrainImages();
                _terrainRasterFailed = key;
                _invalidateVisual();
            }
        }
        else
        {
            _ = task.Exception;
            if (current && task.IsFaulted) _terrainRasterFailed = key;
            if (_terrainRasterDesired is not null) _invalidateVisual();
        }
        if (result is not null)
            foreach (var run in result.Runs) run.Bitmap?.Dispose();
    }

    private void BuildTerrainNavigationWires(MapTerrain[] terrains, HashSet<MapTerrain> selectedTerrains)
    {
        for (int start = 0; start < terrains.Length;)
        {
            if (selectedTerrains.Contains(terrains[start]))
            {
                _terrainNavigationWires.Add((null, terrains[start++]));
                continue;
            }
            int end = start;
            while (end < terrains.Length && end - start < 32 && !selectedTerrains.Contains(terrains[end])) end++;
            var segments = new List<SKPoint>();
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
            for (int index = start; index < end; index++)
                AppendTerrainNavigationSegments(segments, WireframeFor(terrains[index]),
                    ref minX, ref minY, ref maxX, ref maxY);
            if (double.IsFinite(minX))
                _terrainNavigationWires.Add((new TerrainNavigationChunk(segments.ToArray(),
                    new Rect(minX, minY, maxX - minX, maxY - minY)), null));
            start = end;
        }
    }

    private void AppendTerrainNavigationSegments(List<SKPoint> segments, TerrainWireframe terrain,
        ref double minX, ref double minY, ref double maxX, ref double maxY)
    {
        for (int x = 0; x < terrain.Width; x++)
        for (int y = 0; y < terrain.Height; y++)
        {
            int index = x * terrain.Height + y;
            Vector2 projected = _projection.Project(terrain.Vertices[index]);
            var point = new SKPoint(projected.X, -projected.Y);
            minX = Math.Min(minX, point.X);
            minY = Math.Min(minY, point.Y);
            maxX = Math.Max(maxX, point.X);
            maxY = Math.Max(maxY, point.Y);
            if (x + 1 < terrain.Width)
            {
                Vector2 neighbor = _projection.Project(terrain.Vertices[index + terrain.Height]);
                segments.Add(point);
                segments.Add(new SKPoint(neighbor.X, -neighbor.Y));
            }
            if (y + 1 < terrain.Height)
            {
                Vector2 neighbor = _projection.Project(terrain.Vertices[index + 1]);
                segments.Add(point);
                segments.Add(new SKPoint(neighbor.X, -neighbor.Y));
            }
        }
    }

    private void DrawTerrainNavigationWires(DrawingContext context, IReadOnlySet<object> selectedObjects,
        Point origin, double renderScaling, bool exact = false)
    {
        double zoom = _projection.Zoom;
        Rect viewport = new(_projection.Size);
        foreach (var wire in _terrainNavigationWires)
        {
            if (wire.Chunk is { } chunk)
            {
                Rect bounds = chunk.Bounds;
                Rect screen = new(origin.X + bounds.X * zoom, origin.Y + bounds.Y * zoom,
                    bounds.Width * zoom, bounds.Height * zoom);
                if (!viewport.Intersects(screen.Inflate(2))) continue;
                context.Custom(new TerrainSegmentsOperation(exact ? chunk.OriginalSegments : chunk.Segments(zoom * renderScaling),
                    screen.Inflate(2), origin, zoom, _terrainFallbackPen));
            }
            else if (wire.SelectedTerrain is { } terrain)
                DrawTerrain(context, WireframeFor(terrain), selectedObjects.Contains(terrain), !terrain.IsCurve);
        }
    }

    private sealed class TerrainSegmentsOperation(SKPoint[] segments, Rect bounds, Point origin, double zoom,
        ImmutablePen fallbackPen)
        : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point point) => false;
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() { }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is { } feature)
            {
                using var lease = feature.Lease();
                using var paint = new SKPaint
                {
                    Color = new SKColor(TerrainColor.R, TerrainColor.G, TerrainColor.B,
                        (byte)Math.Clamp(Math.Round(255 * lease.CurrentOpacity), 0, 255)),
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = (float)(TerrainWireWidth / zoom),
                    StrokeCap = SKStrokeCap.Butt,
                    StrokeJoin = SKStrokeJoin.Miter
                };
                SKCanvas canvas = lease.SkCanvas;
                canvas.Save();
                canvas.Translate((float)origin.X, (float)origin.Y);
                canvas.Scale((float)zoom);
                canvas.DrawPoints(SKPointMode.Lines, segments, paint);
                canvas.Restore();
                return;
            }

            for (int index = 0; index < segments.Length; index += 2)
                context.DrawLine(fallbackPen,
                    new Point(origin.X + segments[index].X * zoom, origin.Y + segments[index].Y * zoom),
                    new Point(origin.X + segments[index + 1].X * zoom, origin.Y + segments[index + 1].Y * zoom));
        }
    }

    private bool TryExactTerrainImage(Point origin, double renderScaling, out Point alignedOrigin)
    {
        alignedOrigin = origin;
        if (!_terrainWires.Any(wire => wire.Image is not null) ||
            _terrainWireSize != _projection.Size || _terrainWireScaling != renderScaling) return false;
        double ratio = _projection.Zoom / _terrainWireZoom;
        if (Math.Abs(ratio - 1) * Math.Max(_terrainWireImageSize.Width, _terrainWireImageSize.Height) * renderScaling >= 0.01)
            return false;
        double dx = (origin.X - _terrainWireOrigin.X) * renderScaling;
        double dy = (origin.Y - _terrainWireOrigin.Y) * renderScaling;
        double xPixels = Math.Round(dx), yPixels = Math.Round(dy);
        if (Math.Abs(dx - xPixels) >= 0.01 || Math.Abs(dy - yPixels) >= 0.01) return false;
        alignedOrigin = new Point(_terrainWireOrigin.X + xPixels / renderScaling,
            _terrainWireOrigin.Y + yPixels / renderScaling);
        Rect destination = TerrainImageDestination(alignedOrigin, 1);
        return destination.Left <= 0 && destination.Top <= 0 &&
            destination.Right >= _projection.Size.Width && destination.Bottom >= _projection.Size.Height;
    }

    private bool CanProjectTerrainImage(Point origin, double renderScaling)
    {
        if (_terrainWireSize != _projection.Size || _terrainWireScaling != renderScaling) return false;
        double ratio = _projection.Zoom / _terrainWireZoom;
        if (ratio is < 0.82 or > 1.22) return false;
        Rect destination = TerrainImageDestination(origin, ratio);
        return destination.Left <= 0 && destination.Top <= 0 &&
            destination.Right >= _projection.Size.Width && destination.Bottom >= _projection.Size.Height;
    }

    private Rect TerrainImageDestination(Point origin, double ratio)
    {
        return new Rect(origin.X - ratio * (_terrainWireOrigin.X + _terrainWirePadding.X),
            origin.Y - ratio * (_terrainWireOrigin.Y + _terrainWirePadding.Y),
            _terrainWireImageSize.Width * ratio, _terrainWireImageSize.Height * ratio);
    }

    private static (TerrainWireSource[] Sources, Vector3[] Vertices)? CaptureTerrainSources(MapTerrain[] terrains)
    {
        long vertexCount = 0;
        foreach (MapTerrain terrain in terrains) vertexCount += terrain.Vertices.Length;
        if (vertexCount > Array.MaxLength) return null;

        var sources = new TerrainWireSource[terrains.Length];
        var vertices = new Vector3[(int)vertexCount];
        int offset = 0;
        for (int index = 0; index < terrains.Length; index++)
        {
            MapTerrain terrain = terrains[index];
            Vector3[] positions = terrain.Vertices;
            sources[index] = new TerrainWireSource(terrain.IsCurve, terrain.Width, terrain.Height, positions.Length);
            positions.AsSpan().CopyTo(vertices.AsSpan(offset));
            offset += positions.Length;
        }
        return (sources, vertices);
    }

    private bool TerrainSourcesMatch(MapDocument document)
    {
        if (_terrainWireSources is not { } snapshot) return false;
        int index = 0;
        int offset = 0;
        foreach (MapTerrain terrain in document.Terrains)
        {
            if (index == snapshot.Sources.Length) return false;
            TerrainWireSource source = snapshot.Sources[index++];
            if (terrain.IsCurve != source.IsCurve || terrain.Width != source.Width ||
                terrain.Height != source.Height || terrain.Vertices.Length != source.VertexCount ||
                !terrain.Vertices.AsSpan().SequenceEqual(snapshot.Vertices.AsSpan(offset, source.VertexCount)))
                return false;
            offset += source.VertexCount;
        }
        return index == snapshot.Sources.Length;
    }

    private void PrepareBrushWires(MapDocument document)
    {
        Point origin = _projection.ToScreen(Vector2.Zero);
        double zoom = _projection.Zoom;
        _wireTransform = new Matrix(zoom, 0, 0, -zoom, origin.X, origin.Y);
        if (!ReferenceEquals(_brushWireDocument, document) || _brushWirePlane != _projection.Plane)
        {
            _brushWires.Clear();
            _brushWireDocument = document;
            _brushWirePlane = _projection.Plane;
        }
        if (_wirePenZoom == zoom) return;
        _wirePenZoom = zoom;
        _brushWirePen = ScaledWirePen(BrushPen);
        _clipBrushWirePen = ScaledWirePen(ClipBrushPen);
        _ladderBrushWirePen = ScaledWirePen(LadderBrushPen);
        _entityWirePen = ScaledWirePen(EntityPen);
        _selectedWirePen = ScaledWirePen(SelectedPen);
    }

    private Pen ScaledWirePen(Pen pen) => new(pen.Brush, pen.Thickness / _projection.Zoom);

    private Pen BrushWirePen(Pen pen) =>
        ReferenceEquals(pen, LadderBrushPen) ? _ladderBrushWirePen :
        ReferenceEquals(pen, ClipBrushPen) ? _clipBrushWirePen : _brushWirePen;

    private Point WirePoint(Vector3 position)
    {
        Vector2 projected = _projection.Project(position);
        return new Point(projected.X, projected.Y);
    }

    private void DrawUnchangedBrush(DrawingContext context, MapBrush brush)
    {
        IReadOnlyList<MapPolygon> polygons = brush.GetPolygons();
        if (!_brushWires.TryGetValue(brush, out var cached) || !ReferenceEquals(cached.Polygons, polygons))
        {
            var wires = new List<(Pen Pen, StreamGeometry Geometry)>();
            for (int start = 0; start < polygons.Count;)
            {
                Pen pen = BrushOutlinePen(polygons[start]);
                var geometry = new StreamGeometry();
                using var path = geometry.Open();
                do
                {
                    Vector3[] vertices = polygons[start++].Vertices;
                    if (vertices.Length < 2) continue;
                    path.BeginFigure(WirePoint(vertices[0]), false);
                    for (int index = 1; index < vertices.Length; index++) path.LineTo(WirePoint(vertices[index]));
                    path.EndFigure(true);
                } while (start < polygons.Count && ReferenceEquals(pen, BrushOutlinePen(polygons[start])));
                wires.Add((pen, geometry));
            }
            cached = (polygons, wires);
            _brushWires[brush] = cached;
        }
        foreach (var wire in cached.Wires)
            context.DrawGeometry(null, BrushWirePen(wire.Pen), wire.Geometry);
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
            DrawText(context, "Preview - Enter: apply - Esc: cancel", end + new Vector(8, 8), SelectionBrush);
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

    private void DrawNavigationLinks(DrawingContext context, MapDocument document, MapEntity source)
    {
        if (!source.TryGetOrigin(out Vector3 origin)) return;
        NavigationEditing.Link[] links;
        try { links = NavigationEditing.ReadLinks(source); }
        catch (ArgumentException) { return; }
        foreach (NavigationEditing.Link link in links)
        {
            MapEntity? target = document.Entities.FirstOrDefault(entity => NavigationEditing.IsNode(entity) &&
                entity.Properties["nav_id"] == link.Target);
            if (target is null || !target.TryGetOrigin(out Vector3 destination)) continue;
            Point start = _projection.ToScreen(origin), end = _projection.ToScreen(destination);
            if (link.OneWay) DrawArrow(context, start, end, TargetPen);
            else context.DrawLine(TargetPen, start, end);
            if (link.Type != "walk")
                DrawText(context, link.Type, new Point((start.X + end.X) / 2, (start.Y + end.Y) / 2), MutedBrush);
        }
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
            var key = (label.Text, label.Brush);
            if (!_entityLabelText.TryGetValue(key, out FormattedText? text))
            {
                text = new FormattedText(label.Text, CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, Typeface.Default, 11, label.Brush);
                _entityLabelText.Add(key, text);
            }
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
