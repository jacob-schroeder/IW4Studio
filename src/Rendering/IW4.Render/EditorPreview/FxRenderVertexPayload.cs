using System.Numerics;
using System.Runtime.InteropServices;
using IW4.Game.Assets.TechniqueSet;
using IW4.Render.Shaders;
using static IW4.Render.Geometry.XSurfaceVertexDecoder;

namespace IW4.Render.EditorPreview;

/// <summary>Projects sampled native, Z-up FX vertices into authored RSX input registers.</summary>
internal static class FxRenderVertexPayload
{
    internal static bool Project(
        FxPreviewVertex[] vertices,
        IReadOnlyList<ShaderVertexInputBinding> bindings,
        out float[] rsxVertexInputs,
        out string blocker)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        var values = new float[checked(vertices.Length * RsxVertexInputCount * RsxVertexInputComponentCount)];
        if (!Project(vertices, bindings, [], MemoryMarshal.Cast<float, Vector4>(values), out blocker))
        {
            rsxVertexInputs = [];
            return false;
        }
        rsxVertexInputs = values;
        return true;
    }

    // Scene preparation uses the complete register file. Streaming draws
    // write only the registers read by the selected vertex program.
    internal static bool Project(
        ReadOnlySpan<FxPreviewVertex> vertices,
        IReadOnlyList<ShaderVertexInputBinding> bindings,
        ReadOnlySpan<int> registers,
        Span<Vector4> destination,
        out string blocker)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        blocker = string.Empty;
        if (vertices.Length % 3 != 0)
        {
            blocker = "FX vertex count is not a complete triangle list";
            return false;
        }
        int stride = registers.IsEmpty ? RsxVertexInputCount : registers.Length;
        if (destination.Length != checked(vertices.Length * stride))
        {
            blocker = "FX RSX vertex destination length does not match the sampled vertices";
            return false;
        }
        if (bindings.Count == 0)
        {
            blocker = "vertexDeclarationRoutes=missing";
            return false;
        }

        Span<int> slots = stackalloc int[RsxVertexInputCount];
        for (int register = 0; register < slots.Length; register++)
            slots[register] = registers.IsEmpty ? register : registers.IndexOf(register);

        uint destinationMask = 0;
        bool requiresTangent = false;
        for (int bindingIndex = 0; bindingIndex < bindings.Count; bindingIndex++)
        {
            ShaderVertexInputBinding binding = bindings[bindingIndex];
            requiresTangent |= binding.Source == MaterialStreamSource.Tangent;
            int destinationIndex = (byte)binding.Destination;
            uint bit = destinationIndex < RsxVertexInputCount ? 1u << destinationIndex : 0u;
            if (bit == 0 || (destinationMask & bit) != 0)
            {
                blocker = $"FX vertex destination {destinationIndex} is invalid or duplicated";
                return false;
            }
            destinationMask |= bit;
            bool supported = binding.Source switch
            {
                MaterialStreamSource.Position => binding.ComponentCount == 4 &&
                    binding.RsxType == RsxVertexElementType.Float32,
                MaterialStreamSource.Color => binding.ComponentCount == 4 &&
                    binding.RsxType == RsxVertexElementType.Unsigned8Normalized,
                MaterialStreamSource.TexCoord0 => binding.ComponentCount == 4
                    ? binding.RsxType == RsxVertexElementType.Float32
                    : binding.ComponentCount == 2 &&
                      binding.RsxType is RsxVertexElementType.Float32 or RsxVertexElementType.Float16,
                MaterialStreamSource.Normal => binding.ComponentCount == 1 &&
                    binding.RsxType == RsxVertexElementType.Signed11_11_10Normalized,
                MaterialStreamSource.Tangent => binding.ComponentCount == 1 &&
                    binding.RsxType == RsxVertexElementType.Signed11_11_10Normalized,
                _ => false
            };
            if (binding.IsDisabledDefaultAttribute || !supported)
            {
                blocker = $"FX vertex stream {binding.Source} is unavailable";
                return false;
            }
        }

        int tintSlot = registers.IndexOf((int)MaterialStreamDestination.Color0);
        bool streamTint = tintSlot >= 0 && (destinationMask & (1u << (int)MaterialStreamDestination.Color0)) == 0;
        for (int vertexIndex = 0; vertexIndex < vertices.Length; vertexIndex++)
        {
            FxPreviewVertex vertex = vertices[vertexIndex];
            if (requiresTangent && !vertex.HasTangent)
            {
                blocker = $"FX vertex {vertexIndex} has no authored tangent";
                return false;
            }
            Span<Vector4> row = destination.Slice(vertexIndex * stride, stride);
            row.Fill(Vector4.UnitW);
            if (streamTint) row[tintSlot] = vertex.Color;
            for (int bindingIndex = 0; bindingIndex < bindings.Count; bindingIndex++)
            {
                ShaderVertexInputBinding binding = bindings[bindingIndex];
                int slot = slots[(byte)binding.Destination];
                if (slot < 0)
                    continue;
                row[slot] = binding.Source switch
                {
                    MaterialStreamSource.Position => new Vector4(vertex.Position, vertex.PositionW),
                    MaterialStreamSource.Color => vertex.Color,
                    MaterialStreamSource.TexCoord0 => binding.ComponentCount == 4
                        ? new Vector4(vertex.Uv, vertex.LightmapUv.X, vertex.LightmapUv.Y)
                        : new Vector4(vertex.Uv, 0f, 1f),
                    MaterialStreamSource.Normal => new Vector4(vertex.Normal, 1f),
                    MaterialStreamSource.Tangent => new Vector4(vertex.Tangent, 1f),
                    _ => default
                };
            }
        }
        return true;
    }
}
