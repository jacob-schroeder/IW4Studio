using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using IW4.Render;
using IW4.Render.EditorPreview;
using IW4.Render.Transforms;
using IW4.Render.WebGpu.XModel;
using Silk.NET.WebGPU;

namespace IW4.Studio.Desktop.Editors.Fx;

internal sealed unsafe class FxSourceViewport : Avalonia.Controls.Image
{
    private readonly GpuPreviewPresenter<WebGpuXModelRenderer> _presenter;
    private readonly Dictionary<string, FxDrawBatch> _batches = new(StringComparer.Ordinal);
    private XModelRenderLod? _materialLod;
    private bool _uploadRequired;
    private bool _startPlaybackAfterUpload;
    private const float VerticalFieldOfView = .85f;
    private const float FrameFill = .82f;
    private string _assetName = "";
    private int? _framedLayer;
    private bool _autoFrame = true;
    private float _yaw = -.9f, _pitch = .2f, _distance = 256;
    private Vector3 _target;
    private readonly PreviewOrbitInput _input;

    internal FxSpritePreview? Preview { get; private set; }
    internal string Notice { get; private set; } = "";
    internal string Failure { get; private set; } = "";
    internal int MaterialCount { get; private set; }
    internal int BlockedMaterials { get; private set; }
    internal string MaterialDetails { get; private set; } = "";
    internal IReadOnlyList<string> FrameIssues { get; private set; } = [];
    internal bool PreparingMaterials => CanDraw && _uploadRequired;
    private bool CanDraw => Failure.Length == 0 && Preview is { HasDrawableElements: true } &&
        _materialLod is { Surfaces.Count: > 0 };
    internal event Action? StateChanged;

    internal FxSourceViewport()
    {
        Focusable = true;
        _input = new PreviewOrbitInput(this, Rotate, Zoom, rightButtonOrbit: true);
        Stretch = Avalonia.Media.Stretch.Fill;
        _presenter = new(
            this, static gpu => new(gpu), Draw, OnRenderFailure,
            () => CanDraw);
        SizeChanged += (_, _) =>
        {
            if (_autoFrame) Frame();
            else Refresh();
        };
        DetachedFromVisualTree += (_, _) => _uploadRequired = true;
    }

    protected override Size ArrangeOverride(Size finalSize) => finalSize;

    internal void BindInput(Control surface) => _input.Attach(surface);

    private void Rotate(Avalonia.Vector delta)
    {
        _autoFrame = false;
        _yaw -= (float)delta.X * 0.008f;
        _pitch = Math.Clamp(_pitch + (float)delta.Y * 0.008f, -1.5f, 1.5f);
        Refresh();
    }

    private void Zoom(double wheel)
    {
        _autoFrame = false;
        _distance = Math.Clamp(_distance * MathF.Exp((float)-wheel * 0.12f), 0.1f, 1_000_000);
        Refresh();
    }

    internal void SetPreview(FxSpritePreview? preview, XModelRenderScene? scene,
        string notice, string assetName, int? selectedLayer = null)
    {
        Preview?.SetPaused(true);
        bool frame = preview is not null && (_autoFrame || _assetName != assetName || _framedLayer != selectedLayer);
        if (preview is not null || assetName.Length == 0)
        {
            _assetName = assetName;
            _framedLayer = selectedLayer;
        }
        _batches.Clear();
        Preview = preview;
        _materialLod = scene?.Lods.FirstOrDefault();
        Notice = notice;
        MaterialCount = BlockedMaterials = 0;
        MaterialDetails = "";
        FrameIssues = [];
        Failure = "";
        _uploadRequired = true;
        _startPlaybackAfterUpload = preview is not null;
        if (!CanDraw)
            _presenter.Clear();
        if (frame) Frame();
        else Refresh();
    }

    internal void Refresh() => _presenter.RequestRender();

    private Vector3 EyeDirection => new(
        MathF.Cos(_pitch) * MathF.Cos(_yaw), MathF.Cos(_pitch) * MathF.Sin(_yaw), MathF.Sin(_pitch));

    internal void Frame()
    {
        _autoFrame = true;
        _yaw = -.9f;
        _pitch = .2f;
        if (Preview is { } preview && Bounds.Width > 0 && Bounds.Height > 0)
        {
            var focus = preview.FocusBounds;
            _target = focus.Center;
            var half = (focus.Max - focus.Min) * .5f;
            Vector3 towardEye = EyeDirection;
            Vector3 right = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, towardEye));
            Vector3 up = Vector3.Cross(towardEye, right);
            float halfHeight = MathF.Tan(VerticalFieldOfView / 2) * FrameFill;
            float halfWidth = halfHeight * (float)(Bounds.Width / Bounds.Height);

            // Fit each corner in perspective, including its distance toward the camera.
            _distance = .1f;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 offset = new((corner & 1) == 0 ? -half.X : half.X,
                    (corner & 2) == 0 ? -half.Y : half.Y, (corner & 4) == 0 ? -half.Z : half.Z);
                float fitX = MathF.Abs(Vector3.Dot(offset, right)) / halfWidth;
                float fitY = MathF.Abs(Vector3.Dot(offset, up)) / halfHeight;
                _distance = MathF.Max(_distance, Vector3.Dot(offset, towardEye) + MathF.Max(fitX, fitY));
            }
        }
        Refresh();
    }

    private void OnRenderFailure(Exception error)
    {
        _uploadRequired = true;
        Preview?.SetPaused(true);
        Failure = error.Message;
        StateChanged?.Invoke();
    }

    private void Draw(CommandEncoder* encoder, TextureView* target, int width, int height)
    {
        var renderer = _presenter.Renderer;
        if (_uploadRequired && _materialLod is { } lod)
        {
            _uploadRequired = false;
            var prepared = renderer.Upload(lod, fx: true);
            MaterialCount = prepared.ExecutableGroupCount;
            BlockedMaterials = prepared.BlockedGroupCount;
            MaterialDetails = string.Join("\n", prepared.Diagnostics);
            if (_startPlaybackAfterUpload && MaterialCount > 0 && Preview is { } ready)
            {
                ready.Restart();
                ready.SetPaused(false);
                _startPlaybackAfterUpload = false;
            }
            StateChanged?.Invoke();
        }

        Vector3 eye = _target + _distance * EyeDirection;
        Vector3 forward = RenderCoordinateConverter.GameToRenderPosition(-EyeDirection);
        var camera = new RenderCamera(RenderCoordinateConverter.GameToRenderPosition(eye),
            MathF.Atan2(forward.X, -forward.Z), MathF.Asin(Math.Clamp(forward.Y, -1f, 1f)),
            VerticalFieldOfView, MathF.Max(.01f, _distance / 10_000), MathF.Max(4096, _distance * 20));
        float materialTime = 0;
        if (MaterialCount > 0 && Preview is { } active)
            active.Sample(eye, _batches, out materialTime);
        else
            _batches.Clear();
        var issues = renderer.RenderFx(encoder, target, width, height, camera, materialTime, _batches);
        if (!FrameIssues.SequenceEqual(issues))
        {
            FrameIssues = issues;
            StateChanged?.Invoke();
        }
        if (MaterialCount > 0 && Preview is { } preview)
        {
            if (preview.IsPlaying)
                _presenter.RequestRender();
            else if (preview.IsFinished)
                StateChanged?.Invoke();
        }
    }
}
