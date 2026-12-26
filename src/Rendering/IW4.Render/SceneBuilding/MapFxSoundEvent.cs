using System.Numerics;

namespace IW4.Render.SceneBuilding;

internal sealed record MapFxSoundEvent(string AliasName, Vector3 Origin,
    double StartMilliseconds, double EndMilliseconds);
