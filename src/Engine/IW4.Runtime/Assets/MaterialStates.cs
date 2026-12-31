using System.Text;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Zone;
using IW4.Game.Pointers;
using IW4.Runtime.Database;
using static System.Buffers.Binary.BinaryPrimitives;
using Owner = IW4.Runtime.Assets.MaterialTechniqueStateOwner;
using Description = IW4.Runtime.Assets.MaterialTechniqueStateDescription;

namespace IW4.Runtime.Assets;

internal sealed record MaterialTechniqueStateDescription(int TechniqueSlot, int PassIndex, uint Hash,
    IReadOnlyList<ushort> CodePixelConstantIndices, IReadOnlyList<ResolvedConstant> PixelConstants)
{
    static bool Same(float left, float right) => !(left < right || left > right);
    internal bool Matches(Description other)
    {
        if (Hash != other.Hash || PixelConstants.Count != other.PixelConstants.Count ||
            !CodePixelConstantIndices.SequenceEqual(other.CodePixelConstantIndices)) return false;
        for (int i = 0; i < PixelConstants.Count; ++i)
        {
            var left = PixelConstants[i];
            var right = other.PixelConstants[i];
            if (left.Destination != right.Destination || !Same(left.Value.X, right.Value.X) || !Same(left.Value.Y, right.Value.Y)
                || !Same(left.Value.Z, right.Value.Z) || !Same(left.Value.W, right.Value.W)) return false;
        }
        return true;
    }
}

internal sealed record MaterialTechniqueStateOwner(IReadOnlyList<Description> Descriptions);

internal static class MaterialTechniqueStateKeyBuilder
{
    static readonly uint[] crcTable = Enumerable.Range(0, 256).Select(i =>
    {
        uint accumulator = (uint)i;
        for (int bit = 8; bit > 0; bit--)
            accumulator = (accumulator >> 1) ^ (0xedb88320u * (accumulator & 1));
        return accumulator;
    }).ToArray();

    internal static uint ComputeCrc32(ReadOnlySpan<byte> bytes)
    {
        uint result = ~0u;
        foreach (byte value in bytes) result = crcTable[(result ^ value) & 255] ^ (result >> 8);
        return result ^ uint.MaxValue;
    }

    public static Description Build(MaterialAsset material, MaterialStableArgumentResolver argumentResolver,
        MaterialPassAsset pass, int techniqueSlot, int passIndex)
    {
        ArgumentNullException.ThrowIfNull(material);
        ArgumentNullException.ThrowIfNull(pass);
        var name = pass.PixelShader?.Name ??
            throw new InvalidDataException($"Material '{material.Info.Name}' technique slot {techniqueSlot} pass {passIndex} has no materialized pixel-shader name for state-key generation.");
        var (ids, values) = argumentResolver.Resolve(pass, requireComplete: true, requireResolved: true);
        return new(techniqueSlot, passIndex, ComputeCrc32(BuildKey(name, ids, values)), Array.AsReadOnly(ids), Array.AsReadOnly(values));
    }

    internal static byte[] BuildKey(string pixelShaderName, IReadOnlyList<ushort> codeConstants, IReadOnlyList<ResolvedConstant> pixelConstants)
    {
        ArgumentNullException.ThrowIfNull(pixelShaderName);
        ArgumentNullException.ThrowIfNull(codeConstants);
        ArgumentNullException.ThrowIfNull(pixelConstants);
        if (codeConstants.Count >= 65536) throw new InvalidDataException("Material pass has too many stable code pixel constants.");
        if (pixelConstants.Count >= 65536) throw new InvalidDataException("Material pass has too many stable material/literal pixel constants.");
        var latin = Encoding.Latin1;
        byte[] buffer = new byte[checked(latin.GetByteCount(pixelShaderName) + 5 + codeConstants.Count * 2 + pixelConstants.Count * 18)];
        int pos = latin.GetBytes(pixelShaderName, buffer) + 1;
        void Short(ushort value)
        {
            WriteUInt16BigEndian(buffer.AsSpan(pos), value);
            pos += 2;
        }
        void Scalar(float value)
        {
            WriteSingleBigEndian(buffer.AsSpan(pos), value);
            pos += 4;
        }
        Short((ushort)codeConstants.Count);
        foreach (var id in codeConstants) Short(id);
        Short((ushort)pixelConstants.Count);
        foreach (var constant in pixelConstants)
        {
            Short(constant.Destination);
            Scalar(constant.Value.X);
            Scalar(constant.Value.Y);
            Scalar(constant.Value.Z);
            Scalar(constant.Value.W);
        }
        return pos == buffer.Length ? buffer :
            throw new InvalidOperationException("Material technique-state key length drifted during serialization.");
    }
}

// Technique-state IDs are process-global and limited to 15 bits.
public sealed class MaterialTechniqueStateCache
{
    Owner?[] table = new Owner?[1 << 15];
    MaterialTechniqueStateCacheTransaction? active;
    public int Count { get; private set; }

    internal static ushort FoldHashToSlot(uint hash) => (ushort)(unchecked((hash >> 16) + hash) & 32767);

    ushort Locate(Owner source, Description description)
    {
        int candidate = FoldHashToSlot(description.Hash);
        while (table[candidate] is {} occupant)
        {
            foreach (var known in occupant.Descriptions)
                if (known.Matches(description)) return (ushort)candidate;
            candidate = (candidate + 1) & 32767;
        }
        if (Count >= 0x6000) throw new InvalidDataException("Material technique-state cache exceeded its 0x6000-entry capacity.");
        ++Count;
        table[candidate] = source;
        return (ushort)candidate;
    }

    internal void ApplyNewProvider(MaterialAsset material, XAssetPool assetPool, XAssetPoolEntry entry)
    {
        ArgumentNullException.ThrowIfNull(material);
        ArgumentNullException.ThrowIfNull(assetPool);
        ArgumentNullException.ThrowIfNull(entry);
        if (!ReferenceEquals(material, entry.Asset))
            throw new InvalidOperationException("Material state IDs can only be assigned to the active incoming provider.");
        if (entry.HeaderBytes.Length < MaterialAsset.SerializedSize)
            throw new InvalidDataException("Canonical Material pool copy is shorter than 0xA8 bytes.");

        var graph = new MaterialGraphResolver(assetPool);
        var techniqueSet = graph.GetTechniqueSet(material);
        if (techniqueSet == null)
            throw new InvalidDataException($"Material '{material.Info.Name}' has no resolved technique set for state assignment.");
        var slots = techniqueSet.TechniqueSlots;
        bool orderedSlots = slots.Count == MaterialAsset.TechniqueSlotCount;
        for (int index = 0; orderedSlots && index < slots.Count; index++)
            orderedSlots = slots[index].Index == index;
        var argumentResolver = new MaterialStableArgumentResolver(material);
        List<Description> passes = [];
        for (int slot = 0; slot < MaterialAsset.TechniqueSlotCount; ++slot)
        {
            var technique = graph.GetTechnique(techniqueSet, slot, orderedSlots);
            if (technique == null) continue;
            if (technique.PassCount == 0 || technique.Passes.Count != technique.PassCount)
                throw new InvalidDataException($"Material '{material.Info.Name}' technique slot {slot} declares {technique.PassCount} pass(es), but {technique.Passes.Count} are materialized.");
            for (int passIndex = 0; passIndex < (technique.PassCount == 2 ? 2 : 1); passIndex++)
                passes.Add(MaterialTechniqueStateKeyBuilder.Build(material, argumentResolver,
                    technique.Passes[passIndex], slot, passIndex));
        }

        var owner = new Owner(passes.AsReadOnly());
        const int stateOffset = 0x44;
        Span<byte> headerIds = stackalloc byte[2 * MaterialAsset.TechniqueSlotCount];
        Span<byte> nativeIds = stackalloc byte[2 * MaterialAsset.TechniqueSlotCount];
        entry.HeaderBytes.Span.Slice(stateOffset, headerIds.Length).CopyTo(headerIds);
        entry.NativePoolCopyBytes.Span.Slice(stateOffset, nativeIds.Length).CopyTo(nativeIds);
        ushort[]? inlineStateIds = null;
        ushort[]? runtimeStateIds = null;
        foreach (var pass in passes)
        {
            ushort id = Locate(owner, pass);
            int relative = 2 * pass.TechniqueSlot;
            if (pass.PassIndex == 0)
            {
                inlineStateIds ??= CopyStateIds(material.InlineTechniqueSlotStateBits);
                inlineStateIds[pass.TechniqueSlot] = id;
                WriteUInt16BigEndian(headerIds[relative..], id);
                WriteUInt16BigEndian(nativeIds[relative..], id);
            }
            else
            {
                var blocks = entry.SourceBlocks ??
                    throw new InvalidDataException($"Material '{entry.Name}' has no source block state for its second-pass technique-state table.");
                int raw = ReadInt32BigEndian(entry.HeaderBytes.Span[0x90..]);
                if (!XPointerCodec.TryDecodeBlockAddress(raw, out XBlockAddress pointer))
                    throw new InvalidDataException($"Material '{entry.Name}' has a two-pass technique but +0x90 is not a materialized runtime table pointer (0x{unchecked((uint)raw):X8}).");
                blocks.WriteUInt16(pointer.Add(relative), id);
                runtimeStateIds ??= CopyStateIds(material.RuntimeTechniqueSlotStateBits);
                runtimeStateIds[pass.TechniqueSlot] = id;
            }
        }
        if (inlineStateIds is not null) material.SetTechniqueSlotStateIds(0, inlineStateIds);
        if (runtimeStateIds is not null) material.SetTechniqueSlotStateIds(1, runtimeStateIds);
        if (inlineStateIds is not null) assetPool.WriteCanonicalHeader(entry.Address, stateOffset, headerIds, nativeIds);
    }

    private static ushort[] CopyStateIds(IReadOnlyList<ushort> source)
    {
        var copy = new ushort[MaterialAsset.TechniqueSlotCount];
        for (int index = 0; index < Math.Min(copy.Length, source.Count); index++)
            copy[index] = source[index];
        return copy;
    }

    internal MaterialTechniqueStateCacheState CaptureState() => new(table[..], Count);
    internal void RestoreState(MaterialTechniqueStateCacheState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        (table, Count) = (state.OwnersByHashSlot[..], state.Count);
    }

    public MaterialTechniqueStateCacheTransaction BeginTransaction() => active = active == null ? new(this, CaptureState()) :
        throw new InvalidOperationException("The material technique-state cache already has an active load transaction.");

    internal void CommitTransaction(MaterialTechniqueStateCacheTransaction transaction) => Close(transaction, null);
    internal void RollbackTransaction(MaterialTechniqueStateCacheTransaction transaction, MaterialTechniqueStateCacheState state) =>
        Close(transaction, state);

    void Close(MaterialTechniqueStateCacheTransaction transaction, MaterialTechniqueStateCacheState? saved)
    {
        if (transaction != active) throw new InvalidOperationException("Material technique-state cache transaction is no longer active.");
        if (saved is {} snapshot) RestoreState(snapshot);
        active = null;
    }
}

// Roll back the probe table when a zone load fails so later zones receive the same IDs.
public sealed class MaterialTechniqueStateCacheTransaction : IDisposable
{
    Tuple<MaterialTechniqueStateCache, MaterialTechniqueStateCacheState>? guard;
    internal MaterialTechniqueStateCacheTransaction(MaterialTechniqueStateCache cache, MaterialTechniqueStateCacheState state) =>
        guard = Tuple.Create(cache, state);
    public void Commit() => Interlocked.Exchange(ref guard, null)?.Item1.CommitTransaction(this);
    public void Dispose()
    {
        if (Interlocked.Exchange(ref guard, null) is {} handle) handle.Item1.RollbackTransaction(this, handle.Item2);
    }
}
