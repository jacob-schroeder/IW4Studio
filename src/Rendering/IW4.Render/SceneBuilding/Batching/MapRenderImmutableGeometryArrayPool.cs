using System.Runtime.InteropServices;

namespace IW4.Render.SceneBuilding.Batching;

/// <summary>
/// Build-local interning for immutable geometry payloads shared by camera
/// color and receiver technique variants. Native rendering keeps geometry
/// ownership independent from the selected material technique; retaining one
/// exact array for byte-identical host payloads preserves that ownership and
/// avoids multiplying the scene working set by every receiver channel.
/// </summary>
internal sealed class MapRenderImmutableGeometryArrayPool
{
    private readonly Lock _gate = new();
    private readonly Dictionary<List<float>, float[]> _floatSources = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<List<uint>, uint[]> _uintSources = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(int Count, int Hash), List<float[]>> _floats = [];
    private readonly Dictionary<(int Count, int Hash), List<uint[]>> _uints = [];

    internal float[] InternFloats(List<float> source) => Intern(source, _floatSources, _floats);

    internal uint[] InternUInts(List<uint> source) => Intern(source, _uintSources, _uints);

    private T[] Intern<T>(
        List<T> source,
        Dictionary<List<T>, T[]> sources,
        Dictionary<(int Count, int Hash), List<T[]>> arrays) where T : unmanaged
    {
        lock (_gate)
        {
            if (sources.TryGetValue(source, out T[]? retained))
                return retained;
        }

        // Builders are frozen before materialization. Compare their bytes so
        // signed zero and distinct NaN payloads stay distinct.
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(source));
        var hash = new HashCode();
        hash.AddBytes(bytes);
        var signature = (source.Count, hash.ToHashCode());
        lock (_gate)
        {
            // Another worker can intern the same list while we hash it.
            if (sources.TryGetValue(source, out T[]? retained))
                return retained;

            if (arrays.TryGetValue(signature, out List<T[]>? candidates))
            {
                foreach (T[] candidate in candidates)
                {
                    if (bytes.SequenceEqual(MemoryMarshal.AsBytes(candidate.AsSpan())))
                    {
                        sources.Add(source, candidate);
                        return candidate;
                    }
                }
            }
            else
            {
                candidates = [];
                arrays.Add(signature, candidates);
            }

            retained = source.ToArray();
            candidates.Add(retained);
            sources.Add(source, retained);
            return retained;
        }
    }
}
