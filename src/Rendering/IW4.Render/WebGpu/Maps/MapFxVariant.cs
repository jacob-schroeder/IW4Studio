using IW4.Render.SceneBuilding;

namespace IW4.Render.WebGpu.Maps;

internal readonly record struct MapFxVariant(string Name, MapFxLighting? Lighting, byte? LightmapIndex = null);
