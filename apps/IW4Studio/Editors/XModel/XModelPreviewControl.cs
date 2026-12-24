using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using IW4.Render;
using IW4.Render.EditorPreview;
using IW4.Render.WebGpu.XModel;
using Silk.NET.WebGPU;
using IW4.Studio.Desktop.ViewModels;

namespace IW4.Studio.Desktop.Editors.XModel;

/// <summary>
/// Avalonia host and camera input for the WebGPU XModel renderer.
/// </summary>
public sealed unsafe class XModelPreviewControl : Avalonia.Controls.Image
{
    public static readonly StyledProperty<XModelRenderScene?> SceneProperty =
        AvaloniaProperty.Register<XModelPreviewControl, XModelRenderScene?>(
            nameof(Scene));

    public static readonly StyledProperty<int> SelectedLodIndexProperty =
        AvaloniaProperty.Register<XModelPreviewControl, int>(
            nameof(SelectedLodIndex),
            -1);

    public static readonly StyledProperty<XAnimPreviewPose?>
        AnimationPoseProperty =
            AvaloniaProperty.Register<
                XModelPreviewControl,
                XAnimPreviewPose?>(nameof(AnimationPose));

    public static readonly StyledProperty<bool> ShowWireframeProperty =
        AvaloniaProperty.Register<XModelPreviewControl, bool>(
            nameof(ShowWireframe));
    public static readonly StyledProperty<bool> ShowCollisionProperty =
        AvaloniaProperty.Register<XModelPreviewControl, bool>(nameof(ShowCollision));

    public static readonly StyledProperty<XModelCameraPreset> CameraPresetProperty =
        AvaloniaProperty.Register<XModelPreviewControl, XModelCameraPreset>(nameof(CameraPreset));

    public static readonly StyledProperty<bool> UseCheckerboardProperty =
        AvaloniaProperty.Register<XModelPreviewControl, bool>(nameof(UseCheckerboard), true);

    public static readonly StyledProperty<bool> UseStudioEnvironmentProperty =
        AvaloniaProperty.Register<XModelPreviewControl, bool>(
            nameof(UseStudioEnvironment),
            true);

    public static readonly StyledProperty<bool> ShowBoneTagsProperty =
        AvaloniaProperty.Register<XModelPreviewControl, bool>(
            nameof(ShowBoneTags));

    public static readonly StyledProperty<bool> IsMaterialAnimationEnabledProperty =
        AvaloniaProperty.Register<XModelPreviewControl, bool>(
            nameof(IsMaterialAnimationEnabled));

    public static readonly StyledProperty<bool> IsMaterialAnimationPausedProperty =
        AvaloniaProperty.Register<XModelPreviewControl, bool>(
            nameof(IsMaterialAnimationPaused));

    private const float FieldOfView = MathF.PI / 4f;
    private readonly PreviewPlaybackClock _materialAnimationClock;
    private readonly GpuPreviewPresenter<WebGpuXModelRenderer> _presenter;
    private XModelRenderLod? _uploadedLod;
    private bool _sessionFailed;
    private int _reportedLodIndex = -1;
    private XModelViewerUploadResult? _uploadResult;
    private string? _rendererFailure;
    private readonly PreviewOrbitCamera _camera;
    private Vector3 _panOffset;
    private IReadOnlyList<ProjectedBoneTag> _projectedBoneTags = [];

    public XModelPreviewControl()
    {
        ClipToBounds = true;
        Focusable = true;
        Stretch = Stretch.Fill;
        _presenter = new(
            this, static gpu => new(gpu), Draw, OnRenderFailure,
            () => !_sessionFailed && SelectedLod is not null);
        _camera = new PreviewOrbitCamera(this, (MathF.PI * 0.75f, MathF.PI * 0.18f, 1f), RedrawPreview, Pan);
        _materialAnimationClock = new PreviewPlaybackClock(_presenter.RequestRender);
        _presenter.VisibilityChanged += UpdateMaterialAnimationClock;
        DetachedFromVisualTree += (_, _) =>
        {
            _uploadedLod = null;
            _sessionFailed = false;
            PublishRendererStatus(-1, null, null);
        };
    }

    internal event EventHandler? ProjectedBoneTagsChanged;

    internal event EventHandler? RendererStatusChanged;

    internal IReadOnlyList<ProjectedBoneTag> ProjectedBoneTags =>
        _projectedBoneTags;

    private XModelRenderLod? SelectedLod => Scene?.Lods.FirstOrDefault(lod =>
        lod.LodIndex == SelectedLodIndex && lod.Surfaces.Count > 0);

    internal int ReportedLodIndex => _reportedLodIndex;

    internal XModelViewerUploadResult? UploadResult => _uploadResult;

    internal string? RendererFailure => _rendererFailure;

    public XModelRenderScene? Scene
    {
        get => GetValue(SceneProperty);
        set => SetValue(SceneProperty, value);
    }

    public int SelectedLodIndex
    {
        get => GetValue(SelectedLodIndexProperty);
        set => SetValue(SelectedLodIndexProperty, value);
    }

    public XAnimPreviewPose? AnimationPose
    {
        get => GetValue(AnimationPoseProperty);
        set => SetValue(AnimationPoseProperty, value);
    }

    public bool ShowWireframe
    {
        get => GetValue(ShowWireframeProperty);
        set => SetValue(ShowWireframeProperty, value);
    }
    public bool ShowCollision
    {
        get => GetValue(ShowCollisionProperty);
        set => SetValue(ShowCollisionProperty, value);
    }

    public XModelCameraPreset CameraPreset
    {
        get => GetValue(CameraPresetProperty);
        set => SetValue(CameraPresetProperty, value);
    }

    public bool UseCheckerboard
    {
        get => GetValue(UseCheckerboardProperty);
        set => SetValue(UseCheckerboardProperty, value);
    }

    public bool UseStudioEnvironment
    {
        get => GetValue(UseStudioEnvironmentProperty);
        set => SetValue(UseStudioEnvironmentProperty, value);
    }

    public bool ShowBoneTags
    {
        get => GetValue(ShowBoneTagsProperty);
        set => SetValue(ShowBoneTagsProperty, value);
    }

    public bool IsMaterialAnimationEnabled
    {
        get => GetValue(IsMaterialAnimationEnabledProperty);
        set => SetValue(IsMaterialAnimationEnabledProperty, value);
    }

    public bool IsMaterialAnimationPaused
    {
        get => GetValue(IsMaterialAnimationPausedProperty);
        set => SetValue(IsMaterialAnimationPausedProperty, value);
    }

    public void ResetMaterialAnimation()
    {
        _materialAnimationClock.Rebase(0);
        _presenter.RequestRender();
    }

    public void Fit()
    {
        _panOffset = Vector3.Zero;
        _camera.Reset(CameraPreset switch
        {
            XModelCameraPreset.Character => (MathF.PI * 0.18f, MathF.PI * 0.035f, 1.16f),
            XModelCameraPreset.Side => (-MathF.PI * 0.5f, 0f, 1.3f),
            XModelCameraPreset.Vehicle => (MathF.PI * 0.34f, MathF.PI * 0.065f, 1.45f),
            _ => null
        });
    }

    internal void AttachCameraInput(Control input) => _camera.AttachInput(input);

    // The parent sizes the viewport. Measuring the last GPU frame feeds its pixel size back into layout.
    protected override Size MeasureOverride(Size availableSize) => default;

    protected override Size ArrangeOverride(Size finalSize) => finalSize;

    private void Draw(CommandEncoder* encoder, TextureView* target, int width, int height)
    {
        if (SelectedLod is not { } lod)
            return;
        var renderer = _presenter.Renderer;
        var uploadResult = _uploadResult;
        if (!ReferenceEquals(_uploadedLod, lod))
        {
            _uploadedLod = lod;
            uploadResult = renderer.Upload(lod);
        }

        RenderCamera camera = lod.Bounds.IsValid
            ? CreateCamera(lod.Bounds, new PixelSize(width, height))
            : CreateEmptyCamera();
        PublishRendererStatus(lod.LodIndex, uploadResult, renderer.UpdateAnimationPose(AnimationPose));
        renderer.Render(encoder, target, width, height, camera, GetMaterialAnimationTimeSeconds(),
            UseStudioEnvironment, ShowWireframe, ShowCollision, UseCheckerboard);
    }

    private void OnRenderFailure(Exception error)
    {
        _uploadedLod = null;
        _sessionFailed = true;
        UpdateMaterialAnimationClock();
        PublishRendererStatus(SelectedLodIndex, _uploadResult, error.Message);
    }

    protected override void OnPropertyChanged(
        AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SceneProperty ||
            change.Property == SelectedLodIndexProperty)
        {
            _uploadedLod = null;
            _sessionFailed = false;
            PublishRendererStatus(-1, null, null);
            if (SelectedLod is null)
                _presenter.Clear();
            Fit();
            UpdateMaterialAnimationClock();
        }
        else if (change.Property == CameraPresetProperty)
        {
            Fit();
        }
        else if (change.Property == ShowWireframeProperty || change.Property == ShowCollisionProperty ||
                 change.Property == UseCheckerboardProperty ||
                 change.Property == UseStudioEnvironmentProperty)
        {
            _presenter.RequestRender();
        }
        else if (change.Property == AnimationPoseProperty)
        {
            RedrawPreview();
        }
        else if (change.Property == ShowBoneTagsProperty)
        {
            RefreshProjectedBoneTags();
        }
        else if (change.Property == IsMaterialAnimationEnabledProperty ||
                 change.Property == IsMaterialAnimationPausedProperty)
        {
            UpdateMaterialAnimationClock();
            if (!IsMaterialAnimationEnabled)
                ResetMaterialAnimation();
            else
                _presenter.RequestRender();
        }
    }

    private void UpdateMaterialAnimationClock() =>
        _materialAnimationClock.SetRunning(_presenter.IsVisible &&
            IsMaterialAnimationEnabled && !IsMaterialAnimationPaused && !_sessionFailed && SelectedLod is not null);

    private float GetMaterialAnimationTimeSeconds() =>
        IsMaterialAnimationEnabled ? (float)_materialAnimationClock.Position() : 0;

    private void RedrawPreview()
    {
        RefreshProjectedBoneTags();
        _presenter.RequestRender();
    }

    private void Pan(Avalonia.Vector delta)
    {
        XModelRenderLod? lod = SelectedLod;
        if (lod is null || !lod.Bounds.IsValid)
            return;

        var pixelSize = new PixelSize(
            Math.Max(1, (int)Math.Ceiling(Bounds.Width)),
            Math.Max(1, (int)Math.Ceiling(Bounds.Height)));
        RenderCamera camera = CreateCamera(lod.Bounds, pixelSize);
        float distance = Vector3.Distance(
            camera.Position,
            lod.Bounds.Center + _panOffset);
        float worldUnitsPerPixel =
            2f * distance * MathF.Tan(FieldOfView * 0.5f) /
            (float)Math.Max(1d, Bounds.Height);
        _panOffset += (
            camera.Right * (float)-delta.X +
            camera.Up * (float)delta.Y) * worldUnitsPerPixel;
        RedrawPreview();
    }

    private RenderCamera CreateCamera(
        RenderBounds bounds,
        PixelSize pixelSize)
    {
        Vector3 center = bounds.Center + _panOffset;
        float radius = MathF.Max(bounds.Radius, 0.001f);
        float aspect = MathF.Max(
            0.01f,
            pixelSize.Width / (float)Math.Max(1, pixelSize.Height));
        float distance = CalculateCameraDistance(radius, aspect);
        Vector3 eyeDirection = CreateViewDirection();
        Vector3 eye = center + eyeDirection * distance;
        Vector3 forward = -eyeDirection;
        float cameraYaw = MathF.Atan2(forward.X, -forward.Z);
        float cameraPitch = MathF.Asin(Math.Clamp(
            forward.Y,
            -1f,
            1f));
        float near = MathF.Max(
            0.0001f,
            MathF.Min(radius * 0.01f, (distance - radius) * 0.5f));
        float far = MathF.Max(near + 1f, distance + radius * 2f);
        return new RenderCamera(
            eye,
            cameraYaw,
            cameraPitch,
            FieldOfView,
            near,
            far);
    }

    private static RenderCamera CreateEmptyCamera() => new(
        new Vector3(0f, 0f, 1f),
        YawRadians: 0f,
        PitchRadians: 0f,
        FieldOfView,
        NearPlane: 0.01f,
        FarPlane: 16f);

    private float CalculateCameraDistance(float radius, float aspect)
    {
        float verticalHalfFov = FieldOfView * 0.5f;
        float horizontalHalfFov = MathF.Atan(
            MathF.Tan(verticalHalfFov) * aspect);
        float limitingHalfFov = MathF.Min(
            verticalHalfFov,
            horizontalHalfFov);
        float fittedDistance = radius /
            MathF.Max(0.01f, MathF.Sin(limitingHalfFov)) * 1.08f;
        return MathF.Max(
            radius * 1.08f,
            fittedDistance / _camera.Zoom);
    }

    private Vector3 CreateViewDirection()
    {
        float cosPitch = MathF.Cos(_camera.Pitch);
        return Vector3.Normalize(new Vector3(
            MathF.Cos(_camera.Yaw) * cosPitch,
            MathF.Sin(_camera.Pitch),
            MathF.Sin(_camera.Yaw) * cosPitch));
    }

    private void RefreshProjectedBoneTags()
    {
        XModelRenderScene? scene = Scene;
        XModelRenderLod? lod = SelectedLod;
        double scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1d;
        var pixelSize = new PixelSize(
            Math.Max(1, (int)(Bounds.Width * scaling)),
            Math.Max(1, (int)(Bounds.Height * scaling)));
        if (!ShowBoneTags ||
            scene is null ||
            scene.Bones.Count == 0 ||
            lod is null ||
            !lod.Bounds.IsValid ||
            pixelSize.Width <= 0 ||
            pixelSize.Height <= 0 ||
            !double.IsFinite(scaling) ||
            scaling <= 0)
        {
            SetProjectedBoneTags([]);
            return;
        }

        RenderCamera camera = CreateCamera(lod.Bounds, pixelSize);
        float aspect = pixelSize.Width /
            (float)Math.Max(1, pixelSize.Height);
        Matrix4x4 viewProjection = camera.ViewProjection(aspect);
        double logicalWidth = pixelSize.Width / scaling;
        double logicalHeight = pixelSize.Height / scaling;
        var projected = new List<ProjectedBoneTag>(scene.Bones.Count);
        XAnimPreviewPose? animationPose = AnimationPose;
        bool hasAnimatedBones =
            animationPose?.Bones.Count == scene.Bones.Count;
        for (int boneIndex = 0;
             boneIndex < scene.Bones.Count;
             boneIndex++)
        {
            XModelRenderBone bone = scene.Bones[boneIndex];
            Vector3 bonePosition = hasAnimatedBones
                ? animationPose!.Bones[boneIndex].Position
                : bone.Position;
            if (string.IsNullOrWhiteSpace(bone.Name) ||
                !IsFinite(bonePosition))
            {
                continue;
            }

            Vector4 clip = Vector4.Transform(
                new Vector4(bonePosition, 1f),
                viewProjection);
            if (!float.IsFinite(clip.X) ||
                !float.IsFinite(clip.Y) ||
                !float.IsFinite(clip.Z) ||
                !float.IsFinite(clip.W) ||
                clip.W <= 0.00001f)
            {
                continue;
            }

            float reciprocalW = 1f / clip.W;
            float x = clip.X * reciprocalW;
            float y = clip.Y * reciprocalW;
            float z = clip.Z * reciprocalW;
            if (x is < -1f or > 1f ||
                y is < -1f or > 1f ||
                z is < 0f or > 1f)
            {
                continue;
            }

            projected.Add(new ProjectedBoneTag(
                bone.Name,
                new Point(
                    (x * 0.5 + 0.5) * logicalWidth,
                    (1 - (y * 0.5 + 0.5)) * logicalHeight)));
        }
        SetProjectedBoneTags(projected);
    }

    private void SetProjectedBoneTags(
        IReadOnlyList<ProjectedBoneTag> projected)
    {
        if (_projectedBoneTags.SequenceEqual(projected))
            return;

        _projectedBoneTags = projected;
        ProjectedBoneTagsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void PublishRendererStatus(
        int lodIndex,
        XModelViewerUploadResult? uploadResult,
        string? rendererFailure)
    {
        if (_reportedLodIndex == lodIndex &&
            string.Equals(
                _rendererFailure,
                rendererFailure,
                StringComparison.Ordinal) &&
            XModelViewerUploadResult.StatusEquals(_uploadResult, uploadResult))
        {
            return;
        }

        _reportedLodIndex = lodIndex;
        _uploadResult = uploadResult;
        _rendererFailure = rendererFailure;
        RendererStatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) &&
        float.IsFinite(value.Y) &&
        float.IsFinite(value.Z);
}
