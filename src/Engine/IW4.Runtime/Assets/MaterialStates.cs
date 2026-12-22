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
    static bool Same(float a, float b) => !(a < b || a > b);
    internal bool Matches(Description other)
    {
        if (Hash != other.Hash || PixelConstants.Count != other.PixelConstants.Count ||
            !CodePixelConstantIndices.SequenceEqual(other.CodePixelConstantIndices)) return false;
        for (int i = 0; i < PixelConstants.Count; ++i)
        {
            var a = PixelConstants[i];
            var b = other.PixelConstants[i];
            if (a.Destination != b.Destination || !Same(a.Value.X, b.Value.X) || !Same(a.Value.Y, b.Value.Y)
                || !Same(a.Value.Z, b.Value.Z) || !Same(a.Value.W, b.Value.W)) return false;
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
        for (int n = 8; n > 0; n--)
            accumulator = (accumulator >> 1) ^ (0xedb88320u * (accumulator & 1));
        return accumulator;
    }).ToArray();

    internal static uint ComputeCrc32(ReadOnlySpan<byte> bytes)
    {
        uint result = ~0u;
        foreach (byte b in bytes) result = crcTable[(result ^ b) & 255] ^ (result >> 8);
        return result ^ uint.MaxValue;
    }

    public static Description Build(MaterialAsset material, MaterialPassAsset pass, int techniqueSlot, int passIndex)
    {
        ArgumentNullException.ThrowIfNull(material);
        ArgumentNullException.ThrowIfNull(pass);
        var name = pass.PixelShader?.Name ??
            throw new InvalidDataException($"Material '{material.Info.Name}' technique slot {techniqueSlot} pass {passIndex} has no materialized pixel-shader name for state-key generation.");
        var args = MaterialStableArgumentResolver.GetStableArguments(pass, requireComplete: true);
        var ids = MaterialStableArgumentResolver.GetCodePixelConstantIndices(args);
        var values = MaterialStableArgumentResolver.ResolvePixelConstants(material, args, requireResolved: true);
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
        void Short(ushort x)
        {
            WriteUInt16BigEndian(buffer.AsSpan(pos), x);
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
        foreach (var p in pixelConstants)
        {
            Short(p.Destination);
            Scalar(p.Value.X);
            Scalar(p.Value.Y);
            Scalar(p.Value.Z);
            Scalar(p.Value.W);
        }
        return pos == buffer.Length ? buffer :
            throw new InvalidOperationException("Material technique-state key length drifted during serialization.");
    }
}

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
        if (graph.GetTechniqueSet(material) == null)
            throw new InvalidDataException($"Material '{material.Info.Name}' has no resolved technique set for state assignment.");
        List<Description> passes = [];
        for (int slot = 0; slot < MaterialAsset.TechniqueSlotCount; ++slot)
        {
            var t = graph.GetTechnique(material, slot);
            if (t == null) continue;
            if (t.PassCount == 0 || t.Passes.Count != t.PassCount)
                throw new InvalidDataException($"Material '{material.Info.Name}' technique slot {slot} declares {t.PassCount} pass(es), but {t.Passes.Count} are materialized.");
            for (int p = 0; p < (t.PassCount == 2 ? 2 : 1); p++)
                passes.Add(MaterialTechniqueStateKeyBuilder.Build(material, t.Passes[p], slot, p));
        }

        var owner = new Owner(passes.AsReadOnly());
        foreach (var d in passes)
        {
            ushort id = Locate(owner, d);
            material.SetTechniqueSlotStateId(d.TechniqueSlot, d.PassIndex, id);
            int relative = 2 * d.TechniqueSlot;
            if (d.PassIndex == 0)
            {
                int inline = 0x44 + relative;
                WriteUInt16BigEndian(entry.HeaderBytes.AsSpan(inline, 2), id);
                if (entry.HeaderBytes != entry.NativePoolCopyBytes)
                    WriteUInt16BigEndian(entry.NativePoolCopyBytes.AsSpan(inline, 2), id);
            }
            else
            {
                var blocks = entry.SourceBlocks ??
                    throw new InvalidDataException($"Material '{entry.Name}' has no source block state for its second-pass technique-state table.");
                int raw = ReadInt32BigEndian(entry.HeaderBytes.AsSpan(0x90));
                if (!XPointerCodec.TryDecodeBlockAddress(raw, out XBlockAddress pointer))
                    throw new InvalidDataException($"Material '{entry.Name}' has a two-pass technique but +0x90 is not a materialized runtime table pointer (0x{unchecked((uint)raw):X8}).");
                blocks.WriteUInt16(pointer.Add(relative), id);
            }
        }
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
