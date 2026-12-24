namespace IW4.Render.EditorPreview;

internal sealed class FxDrawBatch
{
    internal List<FxPreviewVertex> Vertices { get; } = [];
    internal List<FxCloudInstance> Clouds { get; } = [];
    internal List<FxModelInstance> Models { get; } = [];
    internal bool IsEmpty => Vertices.Count == 0 && Clouds.Count == 0 && Models.Count == 0;

    internal void ExpandModels()
    {
        foreach (var model in Models) model.AppendTriangles(Vertices);
        Models.Clear();
    }

    internal void Clear()
    {
        Vertices.Clear();
        Clouds.Clear();
        Models.Clear();
    }

    internal void Append(FxDrawBatch batch)
    {
        Vertices.AddRange(batch.Vertices);
        Clouds.AddRange(batch.Clouds);
        Models.AddRange(batch.Models);
    }
}
