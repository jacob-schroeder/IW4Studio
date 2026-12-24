using System.Numerics;

namespace IW4.Render.Transforms;

/// <summary>
/// Pure matrix operations reproduced from the PS3 viewer/projection builders.
/// Inputs are already expressed in native game coordinates.
/// </summary>
internal static class RenderViewerMatrixMath
{
    public const float ClipScale = 0.99951171875f;

    /// <summary>
    /// Output columns are <c>-axis[1], axis[2], axis[0]</c>. Translation is
    /// deliberately omitted because normal-camera backend source state retains
    /// EyeOffset separately.
    /// </summary>
    public static Matrix4x4 CreateRotationOnlyView(
        Vector3 forwardAxis,
        Vector3 leftAxis,
        Vector3 upAxis)
    {
        ValidateFinite(forwardAxis, nameof(forwardAxis));
        ValidateFinite(leftAxis, nameof(leftAxis));
        ValidateFinite(upAxis, nameof(upAxis));

        return new Matrix4x4(
            -leftAxis.X, upAxis.X, forwardAxis.X, 0f,
            -leftAxis.Y, upAxis.Y, forwardAxis.Y, 0f,
            -leftAxis.Z, upAxis.Z, forwardAxis.Z, 0f,
            0f, 0f, 0f, 1f);
    }

    /// <summary>Creates the PS3 infinite perspective projection.</summary>
    public static Matrix4x4 CreateInfiniteProjection(
        float tanHalfFovX,
        float tanHalfFovY,
        float zNear)
    {
        if (!(tanHalfFovX > 0f) ||
            !(tanHalfFovY > 0f) ||
            !(zNear > 0f) ||
            !float.IsFinite(tanHalfFovX) ||
            !float.IsFinite(tanHalfFovY) ||
            !float.IsFinite(zNear))
        {
            throw new ArgumentOutOfRangeException(
                nameof(tanHalfFovX),
                "PS3 projection parameters must be finite and positive.");
        }

        return new Matrix4x4(
            ClipScale / tanHalfFovX, 0f, 0f, 0f,
            0f, ClipScale / tanHalfFovY, 0f, 0f,
            0f, 0f, ClipScale, 1f,
            0f, 0f, -zNear * ClipScale, 0f);
    }

    /// <summary>
    /// Creates the finite PS3 perspective projection used by local spot-shadow
    /// views. Unlike the normal-camera infinite projection, this native path
    /// uses an exact scalar of one and does not apply <see cref="ClipScale"/>.
    /// </summary>
    public static Matrix4x4 CreateFiniteProjection(
        float tanHalfFovX,
        float tanHalfFovY,
        float zNear,
        float zFar)
    {
        if (!(tanHalfFovX > 0f) ||
            !(tanHalfFovY > 0f) ||
            !(zNear > 0f) ||
            !(zFar > zNear) ||
            !float.IsFinite(tanHalfFovX) ||
            !float.IsFinite(tanHalfFovY) ||
            !float.IsFinite(zNear) ||
            !float.IsFinite(zFar))
        {
            throw new ArgumentOutOfRangeException(
                nameof(tanHalfFovX),
                "PS3 finite-projection parameters must be finite with positive tangents and 0 < zNear < zFar.");
        }

        return new Matrix4x4(
            1f / tanHalfFovX, 0f, 0f, 0f,
            0f, 1f / tanHalfFovY, 0f, 0f,
            0f, 0f, zFar / (zFar - zNear), 1f,
            0f, 0f, zNear * zFar / (zNear - zFar), 0f);
    }

    /// <summary>
    /// Multiplies the row-major matrices with View first and Projection
    /// second.
    /// </summary>
    public static Matrix4x4 CreateViewProjection(
        Matrix4x4 view,
        Matrix4x4 projection) => view * projection;

    private static void ValidateFinite(Vector3 value, string parameterName)
    {
        if (!RenderNumerics.IsFinite(value))
        {
            throw new ArgumentException(
                "PS3 viewer axes must be finite.",
                parameterName);
        }
    }
}
