using System.Numerics;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.GfxMap;
using static System.Buffers.Binary.BinaryPrimitives;

namespace IW4.Formats.Codecs.D3dbsp;

// Group compatible v22 draws before BSP assembly. A batch must remain within
// the same visibility ranges and preserve the order of overlapping paint.
internal static class D3dbspWorldDrawPacker
{
    private const int VertexSize = D3dbspGfxCodec.DiskVertexSize;
    private const int SurfaceSize = D3dbspGfxCodec.DiskTriangleSoupSize;
    private const int HeaderSize = 12;
    private const int BatchSpan = 512;

    internal static (byte[] Triangles, byte[] DrawVerts, byte[] DrawIndices) Pack(
        (byte[] Triangles, byte[] DrawVerts, byte[] DrawIndices) geometry,
        GfxWorldAsset world, ClipMapAsset clip, IReadOnlyCollection<string> groupPaintMaterials,
        IReadOnlyList<ushort> slots, out ushort[] packedSlots, out int[] prefix)
    {
        var (surfaces, verts, indices) = geometry;
        int count = slots.Count;
        if (surfaces.Length != count * SurfaceSize)
            throw new InvalidDataException("World draw packing requires a static world without inline render models.");

        // Each cut marks a change in cell or subtree membership.
        var cuts = new bool[count + 1];
        foreach (GfxCellTree cell in world.CellTrees)
        foreach (GfxAabbTree tree in cell.AabbTrees)
        {
            int end = tree.StartSurfIndex + tree.SurfaceCount;
            if (end > count) throw new InvalidDataException("A visibility range exceeds the world surface count.");
            cuts[tree.StartSurfIndex] = cuts[end] = true;
        }
        var segment = new int[count];
        Array.Fill(segment, -1);
        for (int slot = 0, section = 0; slot < count; slot++)
        {
            int id = slots[slot];
            if (id >= count || segment[id] != -1) throw new InvalidDataException("Invalid surface in partition.");
            if (cuts[slot]) section++;
            segment[id] = section;
        }

        // The linker sorts by material sort key, primary light and material ID.
        // Pack streams in that same per-material order, including blended paint.
        var order = new List<int>(count);
        foreach (var pass in Enumerable.Range(0, count).GroupBy(i =>
                     (Material: ReadUInt16LittleEndian(surfaces.AsSpan(i * SurfaceSize)), Light: surfaces[i * SurfaceSize + 4])))
        {
            var ids = pass.ToArray();
            if (clip.Materials[pass.Key.Material].Name is { } name && groupPaintMaterials.Contains(name))
                GroupPaint(ids, surfaces, verts);
            order.AddRange(ids);
        }
        var vertices = new byte[verts.Length];
        var elements = new byte[indices.Length];
        var rows = new byte[surfaces.Length];
        var mapped = new ushort[count];
        int batches = 0, vertex = 0, element = 0, firstVertex = 0, firstIndex = 0, previous = -1;
        Vector3 lo = default, hi = default;
        foreach (int id in order)
        {
            var row = surfaces.AsSpan(id * SurfaceSize, SurfaceSize);
            int src = ReadInt32LittleEndian(row[12..]);
            int nv = ReadUInt16LittleEndian(row[16..]);
            int ni = ReadUInt16LittleEndian(row[18..]);
            int offset = ReadInt32LittleEndian(row[20..]);
            var points = verts.AsSpan(src * VertexSize, nv * VertexSize);
            var min = new Vector3(float.PositiveInfinity);
            var max = new Vector3(float.NegativeInfinity);
            for (int j = 0; j < points.Length; j += VertexSize)
            {
                var pt = new Vector3(ReadSingleLittleEndian(points[j..]), ReadSingleLittleEndian(points[(j + 4)..]),
                    ReadSingleLittleEndian(points[(j + 8)..]));
                min = Vector3.Min(min, pt);
                max = Vector3.Max(max, pt);
            }
            var span = Vector3.Max(max, hi) - Vector3.Min(min, lo);
            if (previous < 0 || segment[id] != segment[previous] ||
                !row[..HeaderSize].SequenceEqual(surfaces.AsSpan(previous * SurfaceSize, HeaderSize)) ||
                vertex - firstVertex + nv > SrfTriangles.SoftwareTriangleCullVertexLimit ||
                element - firstIndex + ni > ushort.MaxValue ||
                span.X > BatchSpan || span.Y > BatchSpan || span.Z > BatchSpan)
            {
                firstVertex = vertex;
                firstIndex = element;
                lo = min;
                hi = max;
                row[..HeaderSize].CopyTo(rows.AsSpan(batches++ * SurfaceSize));
            }
            lo = Vector3.Min(lo, min);
            hi = Vector3.Max(hi, max);
            previous = id;
            mapped[id] = checked((ushort)(batches - 1));
            points.CopyTo(vertices.AsSpan(vertex * VertexSize));
            for (int j = 0; j < ni; j++)
            {
                int index = ReadUInt16LittleEndian(indices.AsSpan(2 * (offset + j)));
                if (index >= nv) throw new InvalidDataException("Invalid world vertex.");
                WriteUInt16LittleEndian(elements.AsSpan(2 * element++), checked((ushort)(index + vertex - firstVertex)));
            }
            vertex += nv;
            var draw = rows.AsSpan((batches - 1) * SurfaceSize);
            WriteInt32LittleEndian(draw[12..], firstVertex);
            WriteUInt16LittleEndian(draw[16..], checked((ushort)(vertex - firstVertex)));
            WriteUInt16LittleEndian(draw[18..], checked((ushort)(element - firstIndex)));
            WriteInt32LittleEndian(draw[20..], firstIndex);
        }
        if (vertex * VertexSize != vertices.Length || element * 2 != elements.Length)
            throw new InvalidDataException("Expected contiguous unshared BSP geometry.");

        // Compact the permutation, then translate every half-open tree range.
        var seen = new bool[batches];
        prefix = new int[count + 1];
        packedSlots = new ushort[batches];
        int kept = 0;
        for (int i = 0; i < count; i++)
        {
            ushort id = mapped[slots[i]];
            if (!seen[id])
            {
                packedSlots[kept++] = id;
                seen[id] = true;
            }
            prefix[i + 1] = kept;
        }
        if (kept != batches) throw new InvalidDataException("Missing packed surface.");
        return (rows[..(batches * SurfaceSize)], vertices, elements);
    }

    // Within a single terrain paint pass, pull a compatible triangle forward
    // only across disjoint XY footprints. Touching paint keeps its exact order.
    private static void GroupPaint(int[] order, byte[] rows, byte[] verts)
    {
        var boxes = new (Vector2 Lo, Vector2 Hi)[order.Length];
        for (int i = 0; i < order.Length; i++)
        {
            var row = rows.AsSpan(order[i] * SurfaceSize, SurfaceSize);
            if (ReadUInt16LittleEndian(row[16..]) != 3) return;
            int v = ReadInt32LittleEndian(row[12..]) * VertexSize;
            var lo = new Vector2(float.PositiveInfinity);
            var hi = new Vector2(float.NegativeInfinity);
            for (int k = 0; k < 3; k++, v += VertexSize)
            {
                var p = new Vector2(ReadSingleLittleEndian(verts.AsSpan(v)), ReadSingleLittleEndian(verts.AsSpan(v + 4)));
                lo = Vector2.Min(lo, p);
                hi = Vector2.Max(hi, p);
            }
            boxes[i] = (lo, hi);
        }
        bool Same(int a, int b) => rows.AsSpan(order[a] * SurfaceSize, HeaderSize)
            .SequenceEqual(rows.AsSpan(order[b] * SurfaceSize, HeaderSize));
        for (int i = 1; i < order.Length; i++)
        {
            if (Same(i - 1, i)) continue;
            for (int j = i + 1; j < Math.Min(i + 64, order.Length); j++)
            {
                if (!Same(i - 1, j)) continue;
                var box = boxes[j];
                int k = i;
                while (k < j && (box.Hi.X < boxes[k].Lo.X || box.Lo.X > boxes[k].Hi.X ||
                                  box.Hi.Y < boxes[k].Lo.Y || box.Lo.Y > boxes[k].Hi.Y)) k++;
                if (k != j) continue;
                int saved = order[j];
                Array.Copy(order, i, order, i + 1, j - i);
                Array.Copy(boxes, i, boxes, i + 1, j - i);
                order[i] = saved;
                boxes[i] = box;
                break;
            }
        }
    }
}
