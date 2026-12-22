using IW4.Game.Math;
using IW4.Game.Pointers;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;

namespace IW4.Game.Assets.XAnim;

[Flags]
public enum XAnimFlags : byte { None = 0, Loop = 1, Delta = 2, Delta3D = 4 }
public enum XAnimAssetType : byte { Absolute, Relative, Delta, Additive = 6, Delta3D }

// PS3 uses a different order for the ten middle bone-count buckets than the PC layout.
public enum XAnimPartType
{
    NoQuat, SimpleQuat, NormalQuat, PrecisionQuat,
    SimpleQuatNoSize, NormalQuatNoSize, PrecisionQuatNoSize,
    SmallTrans, Trans, TransNoSize, NoTrans, All, Count
}

public sealed class XAnimPartsAsset : BaseAsset
{
    public const int SerializedSize = 88;
    public override XAssetType SerializedAssetType => XAssetType.XAnim;
    public XPointer<string> NamePointer { get; init; }
    public string? Name { get; init; }
    public override string? SerializedAssetName => Name;

    public ushort DataByteCount { get; init; }
    public ushort DataShortCount { get; init; }
    public ushort DataIntCount { get; init; }
    public ushort RandomDataByteCount { get; init; }
    public ushort RandomDataIntCount { get; init; }
    public ushort NumFrames { get; init; }
    public byte Flags { get; init; }
    public XAnimFlags AnimationFlags => (XAnimFlags)Flags;

    // DeltaFlags is the NoQuat count (bucket 0). BoneNameCount holds the total (bucket 11).
    public byte DeltaFlags { get; init; }
    public IReadOnlyList<byte> BoneCounts { get; init; } = Array.Empty<byte>();
    public byte BoneNameCount { get; init; }
    public byte NotifyCount { get; init; }
    // The native getanimassettype reads the whole byte at +0x1E. Keep unlisted values intact.
    public XAnimAssetType AssetType { get; init; }
    public byte Pad1F { get; init; }
    public int RandomDataShortCount { get; init; }
    public int IndexCount { get; init; }
    public float Framerate { get; init; }
    public float Frequency { get; init; }

    public XPointer<ushort[]> NamesPointer { get; init; }
    public IReadOnlyList<ScriptStringReference> Names { get; init; } = Array.Empty<ScriptStringReference>();
    public XPointer<byte[]> DataBytePointer { get; init; }
    public XPointer<short[]> DataShortPointer { get; init; }
    public XPointer<int[]> DataIntPointer { get; init; }
    public XPointer<short[]> RandomDataShortPointer { get; init; }
    public XPointer<byte[]> RandomDataBytePointer { get; init; }
    public XPointer<int[]> RandomDataIntPointer { get; init; }
    public XPointer<object> IndicesPointer { get; init; }
    public XAnimPackedDataStreams PackedDataStreams { get; init; } = new();
    public XAnimFrameIndexStream Indices { get; init; } = new();
    public XPointer<XAnimNotifyInfo[]> NotifyPointer { get; init; }
    public IReadOnlyList<XAnimNotifyInfo> Notify { get; init; } = Array.Empty<XAnimNotifyInfo>();
    public XPointer<XAnimDeltaPart> DeltaPartPointer { get; init; }
    public XAnimDeltaPart? DeltaPart { get; init; }

    public byte GetBoneCount(XAnimPartType partType) => (int)partType switch
    {
        0 => DeltaFlags,
        11 => BoneNameCount,
        >= 1 and <= 10 => BoneCounts[(int)partType - 1],
        _ => throw new ArgumentOutOfRangeException(nameof(partType))
    };
}

public sealed record XAnimNotifyInfo(ScriptStringReference Name, float Time) { public const int SerializedSize = 8; }

public sealed class XAnimPackedDataStreams
{
    public IReadOnlyList<byte> QuantizedBytes { get; init; } = Array.Empty<byte>();
    public IReadOnlyList<short> QuantizedShorts { get; init; } = Array.Empty<short>();
    public IReadOnlyList<int> QuantizedInts { get; init; } = Array.Empty<int>();
    public IReadOnlyList<short> RandomizedQuantizedShorts { get; init; } = Array.Empty<short>();
    public IReadOnlyList<byte> RandomizedQuantizedBytes { get; init; } = Array.Empty<byte>();
    public IReadOnlyList<int> RandomizedQuantizedInts { get; init; } = Array.Empty<int>();
}

public sealed class XAnimFrameIndexStream
{
    public IReadOnlyList<ushort> FrameIndices { get; init; } = Array.Empty<ushort>();
    public int EncodedByteCount { get; init; }
    public bool IsByteEncoded { get; init; }
}

public sealed class XAnimDynamicFrames
{
    public IReadOnlyList<ushort> FrameIndices { get; init; } = Array.Empty<ushort>();
    public int EncodedByteCount { get; init; }
}

public sealed class XAnimDeltaPart
{
    public const int SerializedSize = 12;
    public XPointer<XAnimPartTrans> TransPointer { get; init; }
    public XAnimPartTrans? Trans { get; init; }
    public XPointer<XAnimDeltaPartQuat2> Quat2Pointer { get; init; }
    public XAnimDeltaPartQuat2? Quat2 { get; init; }
    public XPointer<XAnimDeltaPartQuat> QuatPointer { get; init; }
    public XAnimDeltaPartQuat? Quat { get; init; }
}

public sealed class XAnimPartTrans
{
    public const int SerializedSize = 4;
    public ushort Size { get; init; }
    public byte SmallTrans { get; init; }
    public byte Pad3 { get; init; }
    public XAnimPartTransFrame0? Frame0 { get; init; }
    public XAnimPartTransFrames? Frames { get; init; }
}

public sealed record XAnimPartTransFrame0(float X, float Y, float Z) { public const int SerializedSize = 12; }

public sealed class XAnimPartTransFrames
{
    public const int SerializedSize = 28;
    public Vec3 Mins { get; init; }
    public Vec3 Size { get; init; }
    public XPointer<byte[]> FramesPointer { get; init; }
    public XAnimDynamicFrames DynamicFrames { get; init; } = new();
    public XAnimTransFramePayload FramePayload { get; init; } = new EmptyXAnimTransFramePayload();
}

public abstract class XAnimTransFramePayload { }
public sealed class EmptyXAnimTransFramePayload : XAnimTransFramePayload { }
public sealed record SmallXAnimTransFrame(byte X, byte Y, byte Z);
public sealed record LargeXAnimTransFrame(short X, short Y, short Z);

public sealed class SmallXAnimTransFramePayload : XAnimTransFramePayload
{
    public IReadOnlyList<SmallXAnimTransFrame> Frames { get; init; } = Array.Empty<SmallXAnimTransFrame>();
}

public sealed class LargeXAnimTransFramePayload : XAnimTransFramePayload
{
    public IReadOnlyList<LargeXAnimTransFrame> Frames { get; init; } = Array.Empty<LargeXAnimTransFrame>();
}

public sealed record XQuat2(short Value0, short Value1) { public const int SerializedSize = 4; }
public sealed record XQuat(short Value0, short Value1, short Value2, short Value3) { public const int SerializedSize = 8; }

public sealed class XAnimDeltaPartQuat2
{
    public const int SerializedSize = 4;
    public ushort Size { get; init; }
    public byte Pad2 { get; init; }
    public byte Pad3 { get; init; }
    public XQuat2? Frame0 { get; init; }
    public XAnimDeltaPartQuatDataFrames2? Frames { get; init; }
}

public sealed class XAnimDeltaPartQuat
{
    public const int SerializedSize = 4;
    public ushort Size { get; init; }
    public byte Pad2 { get; init; }
    public byte Pad3 { get; init; }
    public XQuat? Frame0 { get; init; }
    public XAnimDeltaPartQuatDataFrames? Frames { get; init; }
}

public sealed class XAnimDeltaPartQuatDataFrames2
{
    public const int SerializedSize = 4;
    public XPointer<XQuat2[]> FramesPointer { get; init; }
    public int FrameCount { get; init; }
    public int DynamicIndexByteCount { get; init; }
    public XAnimDynamicFrames DynamicFrames { get; init; } = new();
    public IReadOnlyList<XQuat2> Frames { get; init; } = Array.Empty<XQuat2>();
}

public sealed class XAnimDeltaPartQuatDataFrames
{
    public const int SerializedSize = 4;
    public XPointer<XQuat[]> FramesPointer { get; init; }
    public int FrameCount { get; init; }
    public int DynamicIndexByteCount { get; init; }
    public XAnimDynamicFrames DynamicFrames { get; init; } = new();
    public IReadOnlyList<XQuat> Frames { get; init; } = Array.Empty<XQuat>();
}
