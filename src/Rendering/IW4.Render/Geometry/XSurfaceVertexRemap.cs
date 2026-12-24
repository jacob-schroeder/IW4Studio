using System.Buffers;
using System.Numerics;

namespace IW4.Render.Geometry;

internal sealed class XSurfaceVertexRemap : IDisposable
{
    private readonly int _count;
    private readonly int[] _indices;
    private readonly Vector3[] _positions;
    private bool _disposed;

    internal XSurfaceVertexRemap(int sourceVertexCount)
    {
        _count = sourceVertexCount;
        int[] indices = ArrayPool<int>.Shared.Rent(sourceVertexCount);
        try
        {
            _positions = ArrayPool<Vector3>.Shared.Rent(sourceVertexCount);
        }
        catch
        {
            ArrayPool<int>.Shared.Return(indices);
            throw;
        }
        _indices = indices;
        _indices.AsSpan(0, sourceVertexCount).Fill(-2);
    }

    internal bool TryResolve(int sourceIndex, out uint outputIndex, out Vector3 position,
        out bool needsDecode)
    {
        outputIndex = 0;
        position = default;
        needsDecode = false;
        if ((uint)sourceIndex >= (uint)_count)
            return false;

        int mapped = _indices[sourceIndex];
        if (mapped == -1)
            return false;
        if (mapped >= 0)
        {
            outputIndex = checked((uint)mapped);
            position = _positions[sourceIndex];
            return true;
        }

        needsDecode = true;
        return true;
    }

    internal void MarkFailed(int sourceIndex) => _indices[sourceIndex] = -1;

    internal void Store(int sourceIndex, uint outputIndex, Vector3 position)
    {
        _positions[sourceIndex] = position;
        _indices[sourceIndex] = checked((int)outputIndex);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        ArrayPool<int>.Shared.Return(_indices);
        ArrayPool<Vector3>.Shared.Return(_positions);
        _disposed = true;
    }
}
