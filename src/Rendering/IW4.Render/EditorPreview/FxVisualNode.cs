namespace IW4.Render.EditorPreview;

internal sealed record FxVisualNode(string? Material,
    IReadOnlyList<(string Material, FxPreviewVertex[] Vertices)>? Model, FxEffectNode? Child,
    FxModelBody? Body = null, string? SoundName = null);
