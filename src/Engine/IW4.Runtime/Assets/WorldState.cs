using IW4.Game.Zone;

namespace IW4.Runtime.Assets.Lifecycle.State;

// Zeroed image side records remain non-authoritative until renderer data is supplied.
public sealed record GfxImageRuntimeRecord(GfxImageRuntimeSideRecord SideRecord, bool IsSideRecordAuthoritative,
    uint AuxiliaryWord, GfxImageRuntimeHeaderState Header, bool StreamPart0Marked, bool StreamPart1Marked,
    bool StreamPart2Marked, bool StreamPart3Marked, bool CardMemoryMarked);

public readonly record struct XModelStreamRuntimeRecord(uint Word0, uint Word1, uint Word2, uint AuxiliaryWord, bool StreamMarked);
internal sealed record XModelStreamRuntimeSnapshot(Dictionary<XAssetRuntimeAllocationKey, XModelStreamRuntimeRecord> Records)
    : IXAssetRuntimeStateSnapshot;

internal sealed record ClipMapRuntimeSnapshot(byte[] Bytes) : IXAssetRuntimeStateSnapshot;
internal sealed record ComWorldRuntimeSnapshot(ComWorldRuntimeRecord State) : IXAssetRuntimeStateSnapshot;

// The collision singleton is a mutable 0x100-byte runtime record.
public sealed class ClipMapRuntimeState : IClipMapRuntimeState
{
    public const int Size = 256;
    byte[] data;
    public ReadOnlyMemory<byte> Bytes => data;

    public ClipMapRuntimeState() => data = new byte[Size];
    public ClipMapRuntimeState(ReadOnlySpan<byte> bytes) => data = Copy(bytes);
    public void Replace(ReadOnlySpan<byte> bytes) => data = Copy(bytes);

    static byte[] Copy(ReadOnlySpan<byte> bytes) => bytes.Length == Size ? bytes.ToArray() :
        throw new ArgumentException($"ClipMap runtime state must be exactly 0x{Size:X} bytes.", nameof(bytes));

    public void ResetPreservingIdentity() => data.AsSpan(4).Clear();
    public IXAssetRuntimeStateSnapshot CaptureSnapshot() => new ClipMapRuntimeSnapshot(data[..]);
    public void RestoreSnapshot(IXAssetRuntimeStateSnapshot snapshot) =>
        data = snapshot is ClipMapRuntimeSnapshot snap ? snap.Bytes[..] :
            throw new ArgumentException("Snapshot does not belong to ClipMap runtime state.", nameof(snapshot));
}

public sealed class ComWorldRuntimeState(ComWorldRuntimeRecord state) : IComWorldRuntimeState
{
    public ComWorldRuntimeRecord State { get; private set; } = state;
    public void Set(ComWorldRuntimeRecord state) => State = state;
    public IXAssetRuntimeStateSnapshot CaptureSnapshot() => new ComWorldRuntimeSnapshot(State);
    public void RestoreSnapshot(IXAssetRuntimeStateSnapshot snapshot) =>
        State = snapshot is ComWorldRuntimeSnapshot snap ? snap.State :
            throw new ArgumentException("Snapshot does not belong to ComWorld runtime state.", nameof(snapshot));
}

public sealed class GfxWorldRuntimeState(bool isBspInUse = false) : IGfxWorldRuntimeState
{
    public bool IsBspInUse { get; private set; } = isBspInUse;
    public XAssetPoolAddress? PendingTextureInitializationAddress { get; private set; }
    public GfxWorldTextureState? TextureState { get; private set; }
    public void SetBspInUse(bool isInUse) => IsBspInUse = isInUse;

    static void Check(XAssetPoolAddress worldAddress)
    {
        if (worldAddress.AssetType is not XAssetType.GfxMap)
            throw new ArgumentException("GfxWorld runtime state requires a GfxMap slot.", nameof(worldAddress));
    }

    public void MarkTextureInitializationPending(XAssetPoolAddress worldAddress)
    {
        Check(worldAddress);
        TextureState = TextureState?.WorldAddress == worldAddress ? TextureState : null;
        PendingTextureInitializationAddress = worldAddress;
    }

    public void ClearTextureState(XAssetPoolAddress worldAddress)
    {
        Check(worldAddress);
        if (worldAddress == TextureState?.WorldAddress) TextureState = null;
        if (worldAddress == PendingTextureInitializationAddress) PendingTextureInitializationAddress = null;
    }

    public void PublishTextureState(GfxWorldTextureState textureState)
    {
        ArgumentNullException.ThrowIfNull(textureState);
        if (PendingTextureInitializationAddress is {} current && textureState.WorldAddress != current)
            throw new InvalidOperationException($"Pending GfxWorld texture initialization belongs to {current}, not {textureState.WorldAddress}.");
        (TextureState, PendingTextureInitializationAddress) = (textureState, (XAssetPoolAddress?)null);
    }

    public IXAssetRuntimeStateSnapshot CaptureSnapshot() =>
        new GfxWorldRuntimeSnapshot(IsBspInUse, PendingTextureInitializationAddress, TextureState);

    public void RestoreSnapshot(IXAssetRuntimeStateSnapshot snapshot)
    {
        if (snapshot is GfxWorldRuntimeSnapshot saved)
            (TextureState, IsBspInUse, PendingTextureInitializationAddress) =
                (saved.TextureState, saved.IsBspInUse, saved.PendingTextureInitializationAddress);
        else throw new ArgumentException("Snapshot does not belong to GfxWorld runtime state.", nameof(snapshot));
    }
}
