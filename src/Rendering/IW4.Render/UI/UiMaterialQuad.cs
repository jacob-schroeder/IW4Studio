namespace IW4.Render.UI;

/// <summary>
/// Four vertices in top-left, top-right, bottom-right, bottom-left order.
/// </summary>
public sealed class UiMaterialQuad
{
    private readonly UiMaterialVertex[] _vertices;

    public UiMaterialQuad(
        UiMaterialVertex topLeft,
        UiMaterialVertex topRight,
        UiMaterialVertex bottomRight,
        UiMaterialVertex bottomLeft)
    {
        _vertices = [topLeft, topRight, bottomRight, bottomLeft];
        if (_vertices.Any(vertex => !vertex.IsFinite))
        {
            throw new ArgumentException(
                "UI material quad vertices must contain only finite values.");
        }

        Vertices = Array.AsReadOnly(_vertices);
    }

    public IReadOnlyList<UiMaterialVertex> Vertices { get; }
}
