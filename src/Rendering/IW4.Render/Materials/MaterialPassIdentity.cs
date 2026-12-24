using IW4.Game.Assets.Material;
using IW4.Render.Techniques;

namespace IW4.Render.Materials;

public sealed record MaterialPassIdentity(
    string MaterialName,
    MaterialSortKey SortKey,
    TechniquePassIdentity TechniquePass)
{
    internal MaterialPassIdentity(MaterialInfo material, TechniquePassIdentity techniquePass)
        : this(material.Name ?? string.Empty, material.SortKey, techniquePass)
    {
    }
}
