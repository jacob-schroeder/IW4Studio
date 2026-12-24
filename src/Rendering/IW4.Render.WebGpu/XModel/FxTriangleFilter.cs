using IW4.Render.EditorPreview;

namespace IW4.Render.WebGpu.XModel;

internal sealed class FxTriangleFilter
{
    private FxPreviewVertex[] _filtered = [];

    internal ReadOnlySpan<FxPreviewVertex> WithTangents(ReadOnlySpan<FxPreviewVertex> vertices)
    {
        int count = 0;
        for (int i = 0; i < vertices.Length; i += 3)
        {
            if (!vertices[i].HasTangent || !vertices[i + 1].HasTangent || !vertices[i + 2].HasTangent)
            {
                if (i == count)
                {
                    if (_filtered.Length < vertices.Length)
                        _filtered = new FxPreviewVertex[vertices.Length];
                    vertices[..i].CopyTo(_filtered);
                }
                continue;
            }
            if (i != count)
                vertices.Slice(i, 3).CopyTo(_filtered.AsSpan(count));
            count += 3;
        }
        if (count == vertices.Length)
            return vertices;
        return _filtered.AsSpan(0, count);
    }
}
