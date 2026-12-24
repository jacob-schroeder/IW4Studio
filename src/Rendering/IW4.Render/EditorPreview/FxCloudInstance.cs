using IW4.Game.Assets.Fx;

namespace IW4.Render.EditorPreview;

internal readonly record struct FxCloudInstance(
    FxCloudShape Shape, bool Spark, FxCloudFrame Current, FxCloudFrame Middle, FxCloudFrame Oldest);
