using System.Numerics;
using System.Runtime.CompilerServices;
using IW4.Render.EditorPreview;
using IW4.Render.Textures;
using IW4.Render.Transforms;
using IW4.Render.Visibility;

namespace IW4.Render.WebGpu.Maps;

internal struct MapFxLightFrame
{
    // 0x3536F8 registers r_dlightLimit with both default and maximum four.
    private const int Limit = 4;
    private InlineArray4<Vector4> _positions;
    private InlineArray4<Vector4> _colors;
    private InlineArray4<Vector4> _directions;
    private InlineArray8<Vector4> _falloff;

    internal void SetFalloff(Texture attenuation)
    {
        // The stock light_dynamic image is a 32x1 single-channel lookup.
        // Pack it into the frame to stay within the camera sampler limit.
        for (int i = 0; i < 32; i++)
        {
            int x = Math.Min(attenuation.Width - 1, (2 * i + 1) * attenuation.Width / 64);
            _falloff[i / 4][i % 4] = attenuation.PixelBytes[4 * x] / 255f;
        }
    }

    internal void Update(IReadOnlyList<FxSceneLight> lights, Vector3 eye, Matrix4x4 viewProjection)
    {
        _positions = default;
        if (lights.Count == 0) return;
        Span<Vector4> planes = stackalloc Vector4[MapRenderCameraFrustum.PlaneCount];
        MapRenderCameraFrustum.BuildPlanes(viewProjection, planes);
        Span<float> scores = stackalloc float[Limit];
        scores.Fill(float.PositiveInfinity);
        for (int i = 0; i < lights.Count; i++)
        {
            FxSceneLight light = lights[i];
            Vector3 position = RenderCoordinateConverter.GameToRenderPosition(light.Position);
            Vector3 direction = RenderCoordinateConverter.GameToRenderPosition(light.Direction);
            float radius = light.Radius;
            float outer = 0, inner = 0;
            if (direction != Vector3.Zero)
            {
                // 0x3730E0 projects the cone back to its apex. PS3 defaults
                // at 0x35371C..0x353844 are radii 36/196, half-angle fraction 0.5.
                float slope = (196f - 36f) / radius;
                float shift = 36f / slope;
                position -= direction * shift;
                radius += shift;
                float angle = MathF.Atan(slope);
                outer = MathF.Cos(angle);
                inner = MathF.Cos(angle * 0.5f);
            }
            var extent = new Vector3(radius);
            if (!MapRenderCameraFrustum.Intersects(new RenderBounds(position - extent, position + extent), planes))
                continue;

            // Prefer lights covering the most of the current view.
            float score = Vector3.DistanceSquared(position, eye) / (radius * radius);
            if (!float.IsFinite(score) || score >= scores[^1]) continue;
            int slot = Limit - 1;
            while (slot > 0 && score < scores[slot - 1])
            {
                scores[slot] = scores[slot - 1];
                _positions[slot] = _positions[slot - 1];
                _colors[slot] = _colors[slot - 1];
                _directions[slot] = _directions[slot - 1];
                slot--;
            }
            scores[slot] = score;
            _positions[slot] = new Vector4(position, 1f / radius);
            _colors[slot] = new Vector4(light.Color, inner);
            _directions[slot] = new Vector4(-direction, outer);
        }
    }
}
