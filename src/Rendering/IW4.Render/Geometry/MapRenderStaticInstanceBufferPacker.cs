using System.Numerics;

namespace IW4.Render.Geometry;

/// <summary>
/// Identifies the semantic value carried by static-instance attribute 12.
/// Row 0x39 and row 0x3A share one physical lane but are not interchangeable.
/// </summary>
internal enum MapRenderStaticInstanceLightingPayload
{
    BaseLightingCoords,
    LightProbeAmbient
}

/// <summary>
/// One canonical CPU packing path for initial and dynamically compacted
/// static-instance buffers. The selected per-instance lighting
/// row is first, followed by the three viewer-placement rows.
/// </summary>
internal static class MapRenderStaticInstanceBufferPacker
{
    internal const int PlacementOnlyFloatStride = 12;
    internal const int LightingAwareFloatStride = 16;

    internal static void PackAll(
        IReadOnlyList<MapRenderStaticModelInstance> instances,
        MapRenderStaticInstanceLightingPayload lightingPayload,
        Span<float> destination,
        Vector4[]? baseLightingCoordinatesByObject = null)
    {
        ArgumentNullException.ThrowIfNull(instances);
        const int stride = LightingAwareFloatStride;
        if (destination.Length < checked(instances.Count * stride))
            throw new ArgumentException(
                "Static instance destination is too small.",
                nameof(destination));

        for (int index = 0; index < instances.Count; index++)
        {
            WriteInstance(
                instances[index],
                lightingPayload,
                destination.Slice(index * stride, stride),
                baseLightingCoordinatesByObject);
        }
    }

    internal static void WriteInstance(
        MapRenderStaticModelInstance instance,
        MapRenderStaticInstanceLightingPayload lightingPayload,
        Span<float> destination,
        Vector4[]? baseLightingCoordinatesByObject)
    {
        var row = lightingPayload switch
        {
            MapRenderStaticInstanceLightingPayload.BaseLightingCoords =>
                ResolveBaseLightingCoordinates(instance, baseLightingCoordinatesByObject),
            MapRenderStaticInstanceLightingPayload.LightProbeAmbient => instance.LightProbeAmbient,
            _ => throw new ArgumentOutOfRangeException(nameof(lightingPayload))
        };
        WriteVector4(destination, 0, row);
        WritePlacement(instance, destination[4..]);
    }

    internal static void WritePlacement(in MapRenderStaticModelInstance instance, Span<float> destination) =>
        WriteRows(instance.TransformRow0, instance.TransformRow1, instance.TransformRow2, destination);

    internal static void WritePlacement(in StaticModelPlacement placement, Span<float> destination) =>
        WriteRows(placement.Row0, placement.Row1, placement.Row2, destination);

    private static void WriteRows(Vector4 row0, Vector4 row1, Vector4 row2, Span<float> destination)
    {
        WriteVector4(destination, 0, row0);
        WriteVector4(destination, 4, row1);
        WriteVector4(destination, 8, row2);
    }

    private static Vector4 ResolveBaseLightingCoordinates(
        MapRenderStaticModelInstance instance,
        Vector4[]? baseLightingCoordinatesByObject)
    {
        if (baseLightingCoordinatesByObject is null)
            return instance.BaseLightingCoords;
        if ((uint)instance.ObjectIndex >=
            (uint)baseLightingCoordinatesByObject.Length)
        {
            throw new ArgumentOutOfRangeException(
                nameof(baseLightingCoordinatesByObject),
                instance.ObjectIndex,
                "A static instance has no working-set lighting-coordinate row.");
        }
        return baseLightingCoordinatesByObject[instance.ObjectIndex];
    }

    private static void WriteVector4(
        Span<float> destination,
        int offset,
        System.Numerics.Vector4 value)
    {
        destination[offset] = value.X;
        destination[offset + 1] = value.Y;
        destination[offset + 2] = value.Z;
        destination[offset + 3] = value.W;
    }
}
