using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.Viewports.Orthographic;

internal enum EntityLabelMode { Auto, Selected, All }

public sealed class OrthoViewport : Control
{
    private readonly OrthographicProjection _projection = new();
    private readonly OrthographicDrawing _drawing;
    private readonly OrthographicGestures _gestures;
    private readonly DispatcherTimer _navigationIdle = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private ContextMenu? _objectMenu;

    internal EntityLabelMode LabelMode
    {
        get => _drawing.LabelMode;
        set { _drawing.LabelMode = value; InvalidateVisual(); }
    }

    public OrthoViewport()
    {
        _drawing = new OrthographicDrawing(_projection, InvalidateVisual);
        _gestures = new OrthographicGestures(this, _projection);
        _projection.Navigated += () =>
        {
            _navigationIdle.Stop();
            _navigationIdle.Start();
        };
        _navigationIdle.Tick += (_, _) =>
        {
            _navigationIdle.Stop();
            _drawing.FinishNavigation();
        };
        _gestures.ContextMenuRequested += OpenObjectMenu;
        _gestures.CursorStatusChanged += message => CursorStatusChanged?.Invoke(message);
        Focusable = true;
        ClipToBounds = true;
        PointerCaptureLost += (_, _) => { if (_gestures.IsActive) _gestures.CancelGesture(); };
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, OnModelDragOver);
        DragDrop.AddDropHandler(this, OnModelDrop);
    }

    internal EditorSession? Session
    {
        get => _gestures.Session;
        set
        {
            if (ReferenceEquals(Session, value)) return;
            _gestures.CancelGesture();
            _objectMenu?.Close();
            if (Session is { } previous)
            {
                previous.Changed -= SessionChanged;
                previous.TransformPreviewChanged -= TransformPreviewChanged;
                previous.LightInfluencePreviewChanged -= LightInfluencePreviewChanged;
            }
            _gestures.Session = value;
            _drawing.SceneContentChanged();
            _drawing.InvalidateTerrainWires();
            if (Session is { } current)
            {
                current.Changed += SessionChanged;
                current.TransformPreviewChanged += TransformPreviewChanged;
                current.LightInfluencePreviewChanged += LightInfluencePreviewChanged;
            }
            InvalidateVisual();
        }
    }

    public OrthoPlane Plane
    {
        get => _projection.Plane;
        set
        {
            if (Plane == value) return;
            _gestures.CancelGesture();
            _projection.SetPlane(value);
            InvalidateVisual();
        }
    }

    internal event Action<string>? CursorStatusChanged;

    internal event Action? ClipStarted
    {
        add => _gestures.ClipStarted += value;
        remove => _gestures.ClipStarted -= value;
    }

    internal event Action? ClipPreviewChanged
    {
        add => _gestures.ClipPreviewChanged += value;
        remove => _gestures.ClipPreviewChanged -= value;
    }

    internal event Action<BrushKind>? BrushKindRequested;
    internal event Action<string, IReadOnlyList<MapBrush>, BrushFaceSelection?>? BrushToolMaterialRequested;
    internal Func<IEnumerable<string>>? ToolMaterialNames { get; set; }
    internal event Action? WaterRequested;
    internal event Action<MapEntity>? EntityInspectorRequested;
    internal event Action<MapEntity>? ScriptRequested;
    internal event Action? ModelsRequested;
    internal event Action? PrefabsRequested;
    internal event Action? OrganizationRequested;
    internal Func<bool>? CanAcceptModelDrop { get; set; }

    internal bool HasClipPreview => _gestures.CanCommitClip;
    internal LeakPath? LeakPath
    {
        get => _drawing.LeakPath;
        set { _drawing.LeakPath = value; InvalidateVisual(); }
    }
    internal int LeakPointIndex
    {
        set { _drawing.LeakPointIndex = value; InvalidateVisual(); }
    }
    internal void FramePoint(Vector3 point) => FrameBounds(point, point);
    internal bool HasActiveGesture => _gestures.IsActive || _gestures.HasClipPreview;
    internal void CompleteGesture() => _gestures.EndGesture(cancel: false);
    internal void CancelGesture() => _gestures.CancelGesture();
    internal bool CommitClip() => _gestures.CommitClip();

    public void FrameAll()
    {
        if (Session is not { } session) return;
        _gestures.CancelGesture();
        if (session.Scene.VisibleBounds is not { } bounds)
        {
            _projection.Reset();
            InvalidateVisual();
            return;
        }
        FrameBounds(bounds.Min, bounds.Max);
    }

    public void FrameSelection(float padding = 0)
    {
        _gestures.CancelGesture();
        if (Session?.SelectionBounds is { } bounds)
            FrameBounds(bounds.Min - new Vector3(padding), bounds.Max + new Vector3(padding));
        else FrameAll();
    }

    internal void FrameBounds(Vector3 minimum, Vector3 maximum)
    {
        _projection.Frame(minimum, maximum);
        InvalidateVisual();
    }

    private void SessionChanged(object? sender, EventArgs e)
    {
        _objectMenu?.Close();
        _drawing.SceneContentChanged();
        _gestures.SessionChanged();
    }

    private void TransformPreviewChanged(Matrix4x4 _) => InvalidateVisual();
    private void LightInfluencePreviewChanged(MapEntity _) => InvalidateVisual();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty)
            _projection.Size = Bounds.Size;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        _drawing.Draw(context, Session, _gestures, IsFocused, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1,
            _navigationIdle.IsEnabled);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _gestures.PointerPressed(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _gestures.PointerMoved(e);
        if (Session is not null && !_gestures.IsActive && _gestures.PointerInside &&
            _drawing.HoverChanged(_gestures.CursorScreen)) InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _gestures.PointerReleased(e);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_gestures.IsActive) return;
        _projection.ZoomAt(e.GetPosition(this), e.Delta.Y);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _gestures.PointerExited();
    }

    private void OnModelDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = CanAcceptModelDrop?.Invoke() != false &&
            (XModelDrag.TryRead(e.DataTransfer, out _, out _) || DestructibleDrag.Read(e.DataTransfer) is not null ||
             WeaponDrag.IsTurret(e.DataTransfer))
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnModelDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        e.DragEffects = DragDropEffects.None;
        if (CanAcceptModelDrop?.Invoke() == false || Session is not { } session) return;
        try
        {
            DestructiblePreset? destructible = DestructibleDrag.Read(e.DataTransfer);
            bool turret = WeaponDrag.IsTurret(e.DataTransfer);
            XModelSource? model = destructible is null && XModelDrag.TryRead(e.DataTransfer, out string name, out _)
                ? session.Scene.ResolveModel?.Invoke(name) : null;
            if (destructible is null && model is null && !turret) return;
            _gestures.CancelGesture();
            if (session.HasPlacement) session.CancelPlacement();
            Vector2 point = _projection.ToWorld(e.GetPosition(this));
            point = new Vector2(session.Snap(point.X), session.Snap(point.Y));
            Vector3 position = _projection.Unproject(point, session.Snap(session.BrushBottom));
            if (destructible is not null) DestructiblePresets.Place(session, destructible, position);
            else if (turret) GameplayEntityEditing.Place(session, GameplayEntityEditing.TurretClassName, position);
            else if (model is not null) XModelEditing.Place(session, model, position);
            string label = turret ? "Mounted minigun" : destructible?.Name ?? model?.Name ?? "model";
            CursorStatusChanged?.Invoke($"Placed {label} on the {Plane.ToString().ToLowerInvariant()} grid.");
            e.DragEffects = DragDropEffects.Copy;
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidOperationException or IOException)
        { CursorStatusChanged?.Invoke(exception.Message); }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!_gestures.IsActive) Cursor = null;
        if (e.Key == Key.Escape)
        {
            if (HasActiveGesture) _gestures.CancelGesture();
            else if (Session?.HasPlacement == true) Session.CancelPlacement();
            else Session?.Select(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _gestures.HasClipPreview)
        {
            e.Handled = CommitClip();
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (!_gestures.IsActive) Cursor = null;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _navigationIdle.Stop();
        _drawing.InvalidateTerrainWires();
        _gestures.CancelGesture();
        _objectMenu?.Close();
        base.OnDetachedFromVisualTree(e);
    }

    private void OpenObjectMenu(Point point, Vector3 position)
    {
        if (Session is not { } session) return;
        _objectMenu?.Close();
        object? hit = OrthographicGeometry.HitTest(session, _projection, point);
        MapBrush? clickedBrush = OrthographicGeometry.HitTestBrush(session, _projection, point, hit);
        _objectMenu = OrthographicObjectMenu.Open(this, session, hit, clickedBrush, position,
            ToolMaterialNames?.Invoke() ?? [],
            (name, brushes, face) => BrushToolMaterialRequested?.Invoke(name, brushes, face),
            kind => BrushKindRequested?.Invoke(kind),
            () => WaterRequested?.Invoke(),
            entity => EntityInspectorRequested?.Invoke(entity),
            entity => ScriptRequested?.Invoke(entity),
            () => ModelsRequested?.Invoke(),
            () => PrefabsRequested?.Invoke(),
            () => OrganizationRequested?.Invoke(),
            message => CursorStatusChanged?.Invoke(message),
            () => ReferenceEquals(Session, session));
    }
}
