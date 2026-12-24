using System.Numerics;
using IW4.Game.Assets.XModel;

namespace IW4.Render.EditorPreview;

// 0x15CC98 creates a physics body from the selected model and its preset.
// The editor sweeps the oriented collision bounds against the static world.
internal sealed record FxModelBody(Vector3 Center, Vector3 Extent, float Bounce, float Friction)
{
    internal static FxModelBody? FromModel(XModelAsset model)
    {
        if (model.PhysPreset is not { } preset) return null;
        var bounds = model.PhysCollmap?.Bounds ?? model.Bounds;
        var mid = bounds.MidPoint;
        var half = bounds.HalfSize;
        return new FxModelBody(new Vector3(mid.X, mid.Y, mid.Z), new Vector3(half.X, half.Y, half.Z),
            preset.Bounce, preset.Friction);
    }

    internal Vector3 HalfSize(Matrix4x4 axis) =>
        Vector3.Abs(new Vector3(axis.M11, axis.M12, axis.M13)) * Extent.X +
        Vector3.Abs(new Vector3(axis.M21, axis.M22, axis.M23)) * Extent.Y +
        Vector3.Abs(new Vector3(axis.M31, axis.M32, axis.M33)) * Extent.Z;

    internal Vector3 Reflect(Vector3 velocity, Vector3 normal)
    {
        float incoming = Vector3.Dot(normal, velocity);
        Vector3 tangent = velocity - normal * incoming;
        float speed = tangent.Length();
        float impulse = Math.Max(0, -incoming) * (1f + Bounce);
        if (speed > 0 && impulse > 0)
            tangent *= Math.Max(0, 1f - Friction * impulse / speed);
        return tangent + normal * Math.Max(0, -incoming * Bounce);
    }
}
