using System.Numerics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using IW4.Render;
using IW4.Render.Picking;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace IW4.Studio.Desktop.Views;

/// <summary>
/// Owns input and picking state shared by all native map windows.
/// </summary>
internal sealed class NativeMapRenderInteraction : IDisposable
{
    private readonly MapRenderScene _scene;
    private readonly Func<string, Task>? _copyTextAsync;
    private IInputContext? _input;
    private IKeyboard? _keyboard;
    private IMouse? _mouse;
    private Vector2 _lastMousePosition;
    private bool _wasDragging;
    private bool _wasPickKeyPressed;
    private bool _wasStatsKeyPressed;
    private MapRenderPickHit? _selectedPick;
    private IReadOnlyList<MapRenderPickCandidate> _selectedPickCandidates = [];
    private IReadOnlyList<MapRenderPickCandidate> _selectedNeighborCandidates = [];
    private bool _lastPickMiss;

    internal NativeMapRenderInteraction(
        MapRenderScene scene,
        RenderCamera initialCamera,
        Func<string, Task>? copyTextAsync)
    {
        _scene = scene ?? throw new ArgumentNullException(nameof(scene));
        Camera = initialCamera;
        _copyTextAsync = copyTextAsync;
    }

    internal RenderCamera Camera { get; private set; }
    internal bool ShowPerformance { get; private set; }

    internal void Initialize(IWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (_input is not null)
        {
            throw new InvalidOperationException(
                "The native map input context is already initialized.");
        }

        _input = window.CreateInput();
        _keyboard = _input.Keyboards.FirstOrDefault();
        _mouse = _input.Mice.FirstOrDefault();
        if (OperatingSystem.IsMacOS() && _keyboard is not null)
            _keyboard.KeyDown += HandleQuitShortcut;
    }

    private static void HandleQuitShortcut(IKeyboard keyboard, Key key, int scanCode)
    {
        if (key != Key.Q ||
            !(keyboard.IsKeyPressed(Key.ControlLeft) || keyboard.IsKeyPressed(Key.ControlRight)) ||
            keyboard.IsKeyPressed(Key.SuperLeft) || keyboard.IsKeyPressed(Key.SuperRight) ||
            keyboard.IsKeyPressed(Key.ShiftLeft) || keyboard.IsKeyPressed(Key.ShiftRight) ||
            keyboard.IsKeyPressed(Key.AltLeft) || keyboard.IsKeyPressed(Key.AltRight))
            return;

        // Leave the native key callback before asking Studio to confirm and close its windows.
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            Dispatcher.UIThread.Post(() => desktop.TryShutdown());
    }

    internal bool Update(IWindow window, double elapsedSeconds)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (_keyboard is null)
            return false;

        if (_keyboard.IsKeyPressed(Key.Escape))
            return true;

        bool statsKeyPressed = _keyboard.IsKeyPressed(Key.F12);
        if (statsKeyPressed && !_wasStatsKeyPressed)
            ShowPerformance = !ShowPerformance;
        _wasStatsKeyPressed = statsKeyPressed;

        UpdateMouseLook();
        ApplyPicking(window);

        float delta =
            MapRenderCameraUpdateTiming.ClampElapsedSeconds(elapsedSeconds);
        float yaw = Camera.YawRadians;
        if (_keyboard.IsKeyPressed(Key.Left))
            yaw -= 1.6f * delta;
        if (_keyboard.IsKeyPressed(Key.Right))
            yaw += 1.6f * delta;

        Vector3 movement = Vector3.Zero;
        if (_keyboard.IsKeyPressed(Key.W))
            movement += Camera.Forward;
        if (_keyboard.IsKeyPressed(Key.S))
            movement -= Camera.Forward;
        if (_keyboard.IsKeyPressed(Key.D))
            movement += Camera.Right;
        if (_keyboard.IsKeyPressed(Key.A))
            movement -= Camera.Right;
        if (_keyboard.IsKeyPressed(Key.Up))
            movement += Vector3.UnitY;
        if (_keyboard.IsKeyPressed(Key.Down))
            movement -= Vector3.UnitY;

        float moveSpeed = _keyboard.IsKeyPressed(Key.ShiftLeft)
            ? 2200f
            : 700f;
        Camera = Camera with
        {
            YawRadians = yaw,
            Position = movement == Vector3.Zero
                ? Camera.Position
                : Camera.Position +
                  Vector3.Normalize(movement) * moveSpeed * delta
        };
        return false;
    }

    private void UpdateMouseLook()
    {
        if (_mouse is null)
            return;

        Vector2 position = _mouse.Position;
        if (!_mouse.IsButtonPressed(MouseButton.Left))
        {
            _wasDragging = false;
            _lastMousePosition = position;
            return;
        }

        if (!_wasDragging)
        {
            _wasDragging = true;
            _lastMousePosition = position;
            return;
        }

        Vector2 delta = position - _lastMousePosition;
        _lastMousePosition = position;
        Camera = Camera with
        {
            YawRadians = Camera.YawRadians + delta.X * 0.004f,
            PitchRadians = Math.Clamp(
                Camera.PitchRadians - delta.Y * 0.004f,
                -1.55f,
                1.55f)
        };
    }

    private void ApplyPicking(IWindow window)
    {
        bool isPickKeyPressed = _keyboard?.IsKeyPressed(Key.P) == true;
        if (isPickKeyPressed && !_wasPickKeyPressed)
        {
            PickUnderMouse(window);
            CopyCurrentPickToClipboard();
        }

        _wasPickKeyPressed = isPickKeyPressed;
    }

    private void PickUnderMouse(IWindow window)
    {
        if (_mouse is null)
            return;

        Vector2D<int> size = window.Size;
        Vector2 viewport = new(Math.Max(1, size.X), Math.Max(1, size.Y));
        _selectedPickCandidates = MapRenderPicker.PickCandidates(
            _scene,
            Camera,
            _mouse.Position,
            viewport,
            includeUntexturedGeometry: false,
            includeCollision: false);
        if (MapRenderPicker.TryPick(
                _scene,
                Camera,
                _mouse.Position,
                viewport,
                includeUntexturedGeometry: false,
                includeCollision: false,
                out MapRenderPickHit hit))
        {
            _selectedPick = hit;
            _selectedNeighborCandidates = MapRenderPicker.FindNearbyCandidates(
                _scene,
                hit.Position,
                includeUntexturedGeometry: false,
                includeCollision: false);
            _lastPickMiss = false;
            return;
        }

        _selectedPick = null;
        _selectedNeighborCandidates = [];
        _lastPickMiss = true;
    }

    private void CopyCurrentPickToClipboard()
    {
        if (_copyTextAsync is null)
            return;

        string text = MapRenderPickClipboardFormatter.Format(
            _scene,
            Camera,
            _selectedPick,
            _selectedPickCandidates,
            _selectedNeighborCandidates,
            _lastPickMiss);
        _ = _copyTextAsync(text);
    }

    public void Dispose()
    {
        if (OperatingSystem.IsMacOS() && _keyboard is not null)
            _keyboard.KeyDown -= HandleQuitShortcut;
        _input?.Dispose();
        _input = null;
        _keyboard = null;
        _mouse = null;
    }
}
