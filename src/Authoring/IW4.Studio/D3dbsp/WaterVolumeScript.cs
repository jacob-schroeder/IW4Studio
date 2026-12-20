using System.Globalization;
using System.Numerics;
using System.Text;
using IW4.Formats.SourceFormat.Material;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.RawFile;

namespace IW4.Studio.D3dbsp;

internal static class WaterVolumeScript
{
    internal static RawFileAsset? Create(string mapAssetName, ClipMapAsset collision,
        IReadOnlyDictionary<string, WaterMaterialDefinition> waterMaterials)
    {
        var volumes = new List<Volume>();
        for (int index = 0; index < collision.Brushes.Count; index++)
        {
            var brush = collision.Brushes[index];
            string? materialName = TopMaterialName(collision, brush);
            if (materialName is null || !waterMaterials.TryGetValue(materialName, out WaterMaterialDefinition? material)) continue;
            var bounds = collision.BrushBounds[index];
            var center = bounds.MidPoint;
            var extent = bounds.HalfSize;
            var next = new Volume(new(center.X - extent.X, center.Y - extent.Y, center.Z - extent.Z),
                new(center.X + extent.X, center.Y + extent.Y, center.Z + extent.Z), material, brush.Sides);
            // Adjacent shoreline tiles can share one eye-volume without changing overlap priority.
            while (volumes.Count > 0 && next.CanMerge(volumes[^1]))
            {
                Volume previous = volumes[^1];
                volumes.RemoveAt(volumes.Count - 1);
                next = next with { Min = Vector3.Min(previous.Min, next.Min), Max = Vector3.Max(previous.Max, next.Max) };
            }
            volumes.Add(next);
        }
        if (volumes.Count == 0) return null;

        var setup = new StringBuilder();
        for (int index = 0; index < volumes.Count; index++)
        {
            Volume volume = volumes[index];
            setup.AppendLine("    volume = spawnStruct();");
            setup.AppendLine($"    volume.minimum = {Vector(volume.Min.X, volume.Min.Y, volume.Min.Z)};");
            setup.AppendLine($"    volume.maximum = {Vector(volume.Max.X, volume.Max.Y, volume.Max.Z)};");
            setup.AppendLine("    volume.normals = []; volume.distances = [];");
            var tint = WaterMaterialAuthoring.CreateUnderwaterTint(volume.Material.Red, volume.Material.Green, volume.Material.Blue);
            setup.AppendLine($"    volume.tint = {Vector(tint.X, tint.Y, tint.Z)};");
            foreach (var side in volume.Sides)
            {
                var plane = side.Plane ?? throw new InvalidDataException("A water volume has an unresolved collision plane.");
                setup.AppendLine($"    volume.normals[volume.normals.size] = {Vector(plane.Normal.X, plane.Normal.Y, plane.Normal.Z)};");
                setup.AppendLine($"    volume.distances[volume.distances.size] = {Number(plane.Dist)};");
            }
            setup.AppendLine($"    volume.index = {index};");
            setup.AppendLine($"    level.iw4r_water_volumes[{index}] = volume;");
        }
        using Stream stream = typeof(WaterVolumeScript).Assembly.GetManifestResourceStream("IW4.WaterVolumes.gsc") ??
            throw new InvalidDataException("Missing packaged water-volume script.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string script = reader.ReadToEnd()
            .Replace("__VOLUMES__", setup.ToString(), StringComparison.Ordinal)
            .Replace("__OPACITY__", Number(WaterMaterialAuthoring.UnderwaterOpacity), StringComparison.Ordinal)
            .Replace("__FADE__", Number(WaterMaterialAuthoring.UnderwaterFadeSeconds), StringComparison.Ordinal)
            .Replace("__INSET__", Number(WaterMaterialAuthoring.UnderwaterBoundaryInset), StringComparison.Ordinal);
        byte[] bytes = Encoding.ASCII.GetBytes(script);
        return new RawFileAsset { Name = mapAssetName[..^".d3dbsp".Length] + "_water.gsc",
            Len = bytes.Length, CompressedLen = 0, Buffer = [.. bytes, 0] };
    }

    private sealed record Volume(Vector3 Min, Vector3 Max, WaterMaterialDefinition Material, IReadOnlyList<CBrushSide> Sides)
    {
        // Non-axial sides clip the bounding box, so only plain boxes can be joined this way.
        internal bool CanMerge(Volume other) => Sides.Count == 0 && other.Sides.Count == 0 && Material == other.Material &&
            (SharesFace(other, 0, 1, 2) || SharesFace(other, 1, 0, 2) || SharesFace(other, 2, 0, 1));

        private bool SharesFace(Volume other, int axis, int u, int v) =>
            (Max[axis] == other.Min[axis] || Min[axis] == other.Max[axis]) &&
            Min[u] == other.Min[u] && Max[u] == other.Max[u] && Min[v] == other.Min[v] && Max[v] == other.Max[v];
    }

    internal static string Startup(RawFileAsset script)
    {
        string name = script.Name ?? throw new InvalidDataException("Missing water script name.");
        return name[..^4].Replace('/', '\\') + "::main();";
    }

    private static string? TopMaterialName(ClipMapAsset collision, CBrush brush)
    {
        float topNormalZ = float.NegativeInfinity;
        string? topMaterial = null;
        void Consider(int materialIndex, float normalZ)
        {
            string material = collision.Materials[materialIndex].Name ?? "";
            if (normalZ > topNormalZ || normalZ == topNormalZ &&
                (topMaterial is null || string.CompareOrdinal(material, topMaterial) < 0))
            {
                topNormalZ = normalZ;
                topMaterial = material;
            }
        }

        if (brush.EdgeCount.Count > 5 && brush.AxialMaterialNum.Count > 5 && brush.EdgeCount[5] != 0)
            Consider(brush.AxialMaterialNum[5], 1);
        foreach (var side in brush.Sides)
        {
            var plane = side.Plane ?? throw new InvalidDataException("A water volume has an unresolved collision plane.");
            Consider(side.MaterialNum, plane.Normal.Z);
        }
        return topMaterial;
    }

    private static string Vector(float x, float y, float z) => $"({Number(x)}, {Number(y)}, {Number(z)})";
    private static string Number(float value) => float.IsFinite(value)
        ? ((double)value).ToString("0.#########", CultureInfo.InvariantCulture)
        : throw new InvalidDataException("A water volume contains a non-finite value.");
}
