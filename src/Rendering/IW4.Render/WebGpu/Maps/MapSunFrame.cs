using System.Numerics;
using IW4.Game.Assets.GfxMap;
using IW4.Render.WebGpu.Graphics;

namespace IW4.Render.WebGpu.Maps;

// Matches SunFrame in Sun.wgsl. TU 1.14 uses the GfxWorld sun FX vector,
// which can differ from the primary light used for shadow projection.
internal struct MapSunFrame
{
    private Vector4 _center;
    private Vector4 _spriteU;
    private Vector4 _spriteV;
    private Vector4 _spriteChannels;
    private Vector4 _flareChannels;
    private Vector4 _flareRect;
    private Vector4 _strength;
    private Vector4 _targets;
    private Vector4 _fadeIn;
    private Vector4 _fadeOut;

    internal static MapSunFrame Create(MapRenderScene scene, Sunflare sun) => new()
    {
        _spriteChannels = scene.SunSprite is { } sprite ? GpuTextures.ChannelSelectors(sprite.RsxTextureCommandState) : default,
        _flareChannels = scene.SunFlare is { } flare ? GpuTextures.ChannelSelectors(flare.RsxTextureCommandState) : default,
        _fadeIn = new(sun.FlareFadeInTime, sun.BlindFadeInTime, sun.GlareFadeInTime, 0),
        _fadeOut = new(sun.FlareFadeOutTime, sun.BlindFadeOutTime, sun.GlareFadeOutTime, 0)
    };

    internal void Project(Sunflare sun, Vector3 direction, RenderCamera camera, Matrix4x4 viewProjection)
    {
        _center = Vector4.Transform(new Vector4(direction, 0), viewProjection);
        float dot = Vector3.Dot(camera.Forward, direction);
        float flare = Ramp(dot, sun.FlareMinDot, sun.FlareMaxDot);
        // 0x395348 adds the authored size term to the minimum, even at full intensity.
        float size = sun.FlareMinSize + sun.FlareMaxSize * flare;
        _flareRect = new Vector4(0, 0, size / 640, size / 480);
        if (_center.W > 0)
        {
            _flareRect.X = _center.X / _center.W;
            _flareRect.Y = _center.Y / _center.W;
        }
        _strength = new Vector4(flare * sun.FlareMaxAlpha, sun.BlindMaxDarken, sun.GlareMaxLighten, 0);
        _targets = new Vector4(flare > 0 ? 1 : 0, Ramp(dot, sun.BlindMinDot, sun.BlindMaxDot),
            Ramp(dot, sun.GlareMinDot, sun.GlareMaxDot), 0);

        // 0x395710 builds the sprite in the plane perpendicular to the sun.
        Vector3 axis = MathF.Abs(direction.Y) > MathF.Sqrt(0.99f)
            ? Vector3.UnitX
            : new Vector3(-direction.Z, 0, direction.X);
        Vector3 v = Vector3.Normalize(Vector3.Cross(direction, axis)) * (sun.SpriteSize * 0.001311093f);
        Vector3 u = Vector3.Cross(v, direction);
        _spriteU = Vector4.Transform(new Vector4(u, 0), viewProjection);
        _spriteV = Vector4.Transform(new Vector4(v, 0), viewProjection);
    }

    internal readonly bool DrawSprite => _center.W > 0;

    internal readonly bool CanIlluminate(Vector2 queryBounds, bool hasFlare) =>
        _center.W > 0 && MathF.Abs(_flareRect.X) < queryBounds.X && MathF.Abs(_flareRect.Y) < queryBounds.Y &&
        ((hasFlare && _strength.X > 0) || _targets.Y * _strength.Y > 0 || _targets.Z * _strength.Z > 0);

    internal void Advance(float milliseconds, bool refreshCoverage)
    {
        _targets.W = milliseconds;
        _strength.W = refreshCoverage ? 1 : 0;
    }

    private static float Ramp(float dot, float minimum, float maximum) =>
        dot <= minimum ? 0 : dot >= maximum ? 1 : (dot - minimum) / (maximum - minimum);
}
