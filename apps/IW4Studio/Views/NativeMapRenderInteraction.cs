using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using IW4.Game.Assets.Weapon;
using IW4.Render;
using IW4.Render.Collision;
using IW4.Render.Navigation;
using IW4.Render.Picking;
using IW4.Render.Transforms;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace IW4.Studio.Desktop.Views;

/// <summary>
/// Owns input, navigation and picking for one native map window.
/// </summary>
internal sealed class NativeMapRenderInteraction : IDisposable
{
    // Keep the walking horizon upright below RenderCamera's vertical up-hint switch.
    private const float WalkPitchLimit = 1.25f;
    private readonly MapRenderScene _scene;
    private readonly RenderCamera _initialCamera;
    private readonly IReadOnlyList<RenderCamera> _playerStarts;
    private readonly HashSet<Key> _heldKeys = [];
    private readonly Func<string, Task>? _copyTextAsync;
    private IWindow? _window;
    private bool _focused = true;
    private MapWalkMovement? _walk;
    private RenderCamera _walkStart;
    private CursorMode? _previousCursorMode;
    private IInputContext? _input;
    private IKeyboard? _keyboard;
    private IMouse? _mouse;
    private Vector2 _lastMousePosition;
    private bool _wasDragging;
    private bool _firePressed;
    private WalkWeapon? _weapon;
    private long? _stancePressedAt;
    private MapRenderPickHit? _selectedPick;
    private IReadOnlyList<MapRenderPickCandidate> _selectedPickCandidates = [];
    private IReadOnlyList<MapRenderPickCandidate> _selectedNeighborCandidates = [];
    private bool _lastPickMiss;

    internal NativeMapRenderInteraction(
        MapRenderScene scene,
        RenderCamera initialCamera,
        IReadOnlyList<RenderCamera> playerStarts,
        Func<string, Task>? copyTextAsync)
    {
        _scene = scene ?? throw new ArgumentNullException(nameof(scene));
        _initialCamera = initialCamera;
        Camera = initialCamera;
        _playerStarts = playerStarts;
        _copyTextAsync = copyTextAsync;
        if (scene.Collision?.LowestPlayerSurface is null)
            NavigationHint = "Walk unavailable without player collision";
    }

    internal RenderCamera Camera { get; private set; }
    internal bool ShowPerformance { get; private set; }
    internal bool Muted { get; private set; }
    internal bool SuspendAudio => Muted || !_focused || ChoosingWeapon;
    internal bool Walking => _walk is not null;
    internal bool ChoosingWeapon { get; private set; }
    internal string? WeaponName { get; private set; }
    internal string? NavigationHint { get; private set; }
    internal string? WeaponHint { get; private set; }
    internal bool MouseCaptured => _previousCursorMode.HasValue;
    internal int LookSpeedPercent { get; private set; } = 50;
    internal MapWalkMovement? Movement => _walk;
    internal WalkWeapon? VisibleWeapon => Walking ? _weapon : null;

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
        if (_mouse is not null)
            _mouse.MouseDown += OnMouseDown;
        _window = window;
        window.FocusChanged += OnFocusChanged;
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

    private void OnFocusChanged(bool focused)
    {
        _focused = focused;
        if (focused)
        {
            if (Walking && !ChoosingWeapon)
                CaptureMouse();
            return;
        }
        _heldKeys.Clear();
        if (!ChoosingWeapon)
            StopWalking();
    }

    private void StartWalking()
    {
        if (_scene.Collision is not { LowestPlayerSurface: not null } world)
        {
            ShowPerformance = true;
            return;
        }

        // The opening intermission camera can be far outside the playable area.
        // After the user flies elsewhere, prefer the ground below their camera.
        if (Camera.Position == _initialCamera.Position)
        {
            foreach (RenderCamera start in _playerStarts)
                if (TryEnter(world, start)) return;
        }
        if (TryEnter(world, Camera)) return;

        NavigationHint = "No clear ground here. Move and press F to retry.";
        ShowPerformance = true;
    }

    private bool TryEnter(MapCollisionWorld world, RenderCamera start)
    {
        Vector3 feet = RenderCoordinateConverter.RenderToGamePosition(start.Position) -
            Vector3.UnitZ * MapWalkMovement.EyeHeight;
        if (MapWalkMovement.TrySpawn(world, feet) is not { } walk)
            return false;

        _walk = walk;
        NavigationHint = null;
        _walkStart = start with
        {
            Position = RenderCoordinateConverter.GameToRenderPosition(walk.Eye),
            PitchRadians = Math.Clamp(start.PitchRadians, -WalkPitchLimit, WalkPitchLimit),
            FarPlane = Camera.FarPlane
        };
        Camera = _walkStart;
        CaptureMouse();
        return true;
    }

    private void CaptureMouse()
    {
        if (_previousCursorMode is not null) return;
        if (_mouse?.Cursor is { } cursor)
        {
            CursorMode capture = cursor.IsSupported(CursorMode.Disabled) ? CursorMode.Disabled : CursorMode.Raw;
            if (cursor.IsSupported(capture))
            {
                _previousCursorMode = cursor.CursorMode;
                cursor.CursorMode = capture;
            }
        }
        _wasDragging = false;
    }

    private void ReleaseMouse()
    {
        if (_mouse is not null && _previousCursorMode is { } mode)
            _mouse.Cursor.CursorMode = mode;
        _previousCursorMode = null;
        _stancePressedAt = null;
        _wasDragging = false;
        _firePressed = false;
    }

    private void StopWalking()
    {
        if (Walking)
        {
            Camera = Camera with { FieldOfViewRadians = _walkStart.FieldOfViewRadians };
            _weapon?.Reset();
        }
        _walk = null;
        ReleaseMouse();
    }

    internal void Equip(string? name, WalkWeapon? weapon)
    {
        WeaponName = name;
        _weapon = weapon;
        WeaponHint = MissingAnimations(weapon);
        if (Walking)
            Camera = Camera with { FieldOfViewRadians = _walkStart.FieldOfViewRadians };
    }

    private static string? MissingAnimations(WalkWeapon? weapon)
    {
        if (weapon is null) return null;
        var missing = new List<string>();
        if (!weapon.CanAim) missing.Add("ADS");
        if (!weapon.CanReload) missing.Add("reload");
        if (!weapon.Pose.Has(WeaponAnimationSlot.SprintLoop)) missing.Add("sprint");
        return missing.Count == 0 ? null : $"Unavailable animations - {string.Join(", ", missing)}";
    }

    internal void ResumeWalk()
    {
        ChoosingWeapon = false;
        _window?.Focus();
        if (_focused && Walking)
            CaptureMouse();
    }

    private void OnMouseDown(IMouse mouse, MouseButton button)
    {
        if (button == MouseButton.Left && Walking && _focused && !ChoosingWeapon)
            _firePressed = true;
    }

    private bool TakeFireInput()
    {
        // Preserve a short click even when the button was released between frames.
        bool pressed = _firePressed;
        _firePressed = false;
        return pressed || _mouse?.IsButtonPressed(MouseButton.Left) == true;
    }

    internal bool Update(double elapsedSeconds)
    {
        if (!_focused || ChoosingWeapon || _keyboard is not { } keyboard || _window is not { } window)
            return false;

        bool Pressed(Key key)
        {
            if (keyboard.IsKeyPressed(key)) return _heldKeys.Add(key);
            _heldKeys.Remove(key);
            return false;
        }

        if (Pressed(Key.Escape))
        {
            if (_walk is null) return true;
            StopWalking();
            return false;
        }
        if (Pressed(Key.F))
        {
            if (_walk is null) StartWalking();
            else StopWalking();
            return false;
        }
        if (Pressed(Key.F12)) ShowPerformance = !ShowPerformance;
        if (Pressed(Key.M)) Muted = !Muted;
        if (Walking && Pressed(Key.V))
        {
            ChoosingWeapon = true;
            ReleaseMouse();
            return false;
        }
        float previousYaw = Camera.YawRadians;
        float previousPitch = Camera.PitchRadians;
        UpdateMouseLook();
        if (Pressed(Key.P))
        {
            PickUnderMouse(window);
            CopyCurrentPickToClipboard();
        }

        float Axis(Key positive, Key negative) =>
            (keyboard.IsKeyPressed(positive) ? 1 : 0) - (keyboard.IsKeyPressed(negative) ? 1 : 0);

        float delta = MapRenderCameraUpdateTiming.ClampElapsedSeconds(elapsedSeconds);
        float yaw = Camera.YawRadians + Axis(Key.Right, Key.Left) * 1.6f * delta;
        Vector2 input = new(Axis(Key.D, Key.A), Axis(Key.W, Key.S));
        bool sprint = keyboard.IsKeyPressed(Key.ShiftLeft);
        if (_walk is { } walk)
        {
            if (Pressed(Key.C)) _stancePressedAt = Stopwatch.GetTimestamp();
            UpdateStance(walk, keyboard.IsKeyPressed(Key.C));
            if (Pressed(Key.Minus)) LookSpeedPercent = Math.Max(10, LookSpeedPercent - 10);
            if (Pressed(Key.Equal)) LookSpeedPercent = Math.Min(150, LookSpeedPercent + 10);
            UpdateWalk(walk, input, yaw, previousYaw, previousPitch, delta,
                sprint || keyboard.IsKeyPressed(Key.ShiftRight), Pressed(Key.Space),
                Pressed(Key.Home), Pressed(Key.R), elapsedSeconds);
        }
        else
            UpdateFly(input, yaw, delta, sprint, Axis(Key.Up, Key.Down));
        return false;
    }

    private void UpdateStance(MapWalkMovement walk, bool held)
    {
        if (_stancePressedAt is not { } start) return;
        // PS3 cl_stanceHoldTime registers at 0xA1884 with a 300 ms default.
        bool prone = Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 300;
        if (held && !prone) return;
        _stancePressedAt = null;
        walk.ChangeStance(prone ? WalkStance.Prone :
            walk.Stance == WalkStance.Crouched ? WalkStance.Standing : WalkStance.Crouched);
    }

    private void UpdateWalk(MapWalkMovement walk, Vector2 input, float yaw,
        float previousYaw, float previousPitch, float delta, bool sprint, bool jump,
        bool reset, bool reload, double elapsedSeconds)
    {
        if (reset)
        {
            walk.Reset();
            _stancePressedAt = null;
            _weapon?.Reset();
            _firePressed = false;
            Camera = _walkStart;
            return;
        }

        bool fire = TakeFireInput();
        bool aim = _mouse?.IsButtonPressed(MouseButton.Right) == true;
        if (_weapon is { } weapon)
            sprint &= weapon.CanSprint(fire, aim, reload);
        RenderCamera level = Camera with { YawRadians = yaw, PitchRadians = 0 };
        Vector3 forward = RenderCoordinateConverter.RenderToGameUnitDirection(level.Forward);
        walk.Advance(forward, input, sprint, jump, delta, _weapon?.SprintDurationScale ?? 1,
            _weapon?.Aim.Fraction > 0);
        // Game view angles increase left and down; render yaw and pitch increase right and up.
        float yawDelta = -MathF.IEEERemainder(yaw - previousYaw, MathF.Tau);
        float pitchDelta = previousPitch - Camera.PitchRadians;
        _weapon?.Advance(elapsedSeconds, fire, aim, reload, walk, yawDelta, pitchDelta);
        float baseFov = _walkStart.FieldOfViewRadians;
        Camera = Camera with
        {
            YawRadians = yaw,
            FieldOfViewRadians = _weapon?.Aim.FieldOfView(baseFov) ?? baseFov,
            Position = RenderCoordinateConverter.GameToRenderPosition(walk.Eye)
        };
    }

    private void UpdateFly(Vector2 input, float yaw, float delta, bool fast, float vertical)
    {
        Vector3 movement = Camera.Forward * input.Y + Camera.Right * input.X + Vector3.UnitY * vertical;
        float moveSpeed = fast ? 2200f : 700f;
        Camera = Camera with
        {
            YawRadians = yaw,
            Position = movement == Vector3.Zero
                ? Camera.Position
                : Camera.Position +
                  Vector3.Normalize(movement) * moveSpeed * delta
        };
    }

    private void UpdateMouseLook()
    {
        if (_mouse is null)
            return;

        Vector2 position = _mouse.Position;
        MouseButton lookButton = Walking ? MouseButton.Middle : MouseButton.Left;
        if (_previousCursorMode is null && !_mouse.IsButtonPressed(lookButton))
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
        float pitchLimit = _walk is null ? 1.55f : WalkPitchLimit;
        float sensitivity = 0.004f;
        if (Walking)
        {
            // Keep the same screen-space response as the lens narrows.
            float zoom = MathF.Tan(Camera.FieldOfViewRadians / 2) / MathF.Tan(_walkStart.FieldOfViewRadians / 2);
            sensitivity *= LookSpeedPercent / 100f * zoom;
        }
        Camera = Camera with
        {
            YawRadians = Camera.YawRadians + delta.X * sensitivity,
            PitchRadians = Math.Clamp(
                Camera.PitchRadians - delta.Y * sensitivity,
                -pitchLimit,
                pitchLimit)
        };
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
            _previousCursorMode is null ? _mouse.Position : viewport * 0.5f,
            viewport,
            out _selectedPick,
            includeUntexturedGeometry: false,
            includeCollision: false);
        if (_selectedPick is { } hit)
        {
            _selectedNeighborCandidates = MapRenderPicker.FindNearbyCandidates(
                _scene,
                hit.Position,
                includeUntexturedGeometry: false,
                includeCollision: false);
            _lastPickMiss = false;
            return;
        }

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
        if (_window is not null)
            _window.FocusChanged -= OnFocusChanged;
        _window = null;
        StopWalking();
        if (OperatingSystem.IsMacOS() && _keyboard is not null)
            _keyboard.KeyDown -= HandleQuitShortcut;
        if (_mouse is not null)
            _mouse.MouseDown -= OnMouseDown;
        _input?.Dispose();
        _input = null;
        _keyboard = null;
        _mouse = null;
    }
}
