using System.Numerics;

namespace IW4.Render.Transforms;

/// <summary>
/// Shared policy-free normal-camera math. Callers provide the complete camera
/// and aspect ratio; this type supplies no captured or preview defaults.
/// </summary>
internal static class RenderNormalCameraMatrixCalculator
{
    public static void CalculatePs3Native(
        RenderCamera camera,
        float aspectRatio,
        out Matrix4x4 view,
        out Matrix4x4 projection,
        out Matrix4x4 viewProjection,
        out Vector3 eyeOffset)
    {
        if (!(aspectRatio > 0f) || !float.IsFinite(aspectRatio))
        {
            throw new ArgumentOutOfRangeException(
                nameof(aspectRatio),
                "Framebuffer aspect ratio must be finite and positive.");
        }

        eyeOffset = RenderCoordinateConverter.RenderToGamePosition(
            camera.Position);
        Vector3 forwardAxis =
            RenderCoordinateConverter.RenderToGameUnitDirection(
                camera.Forward);
        Vector3 leftAxis =
            -RenderCoordinateConverter.RenderToGameUnitDirection(
                camera.Right);
        Vector3 upAxis =
            RenderCoordinateConverter.RenderToGameUnitDirection(camera.Up);

        view = RenderViewerMatrixMath.CreateRotationOnlyView(
            forwardAxis,
            leftAxis,
            upAxis);
        float tanHalfFovY = MathF.Tan(
            camera.FieldOfViewRadians * 0.5f);
        float tanHalfFovX = tanHalfFovY * aspectRatio;
        projection = RenderViewerMatrixMath.CreateInfiniteProjection(
            tanHalfFovX,
            tanHalfFovY,
            camera.NearPlane);
        viewProjection = RenderViewerMatrixMath.CreateViewProjection(
            view,
            projection);
    }
}
