using IW4.Game.Assets.XAnim;
using IW4.Game.ScriptStrings;
using MapConverter.Game.IW4.PC.Rules;

namespace MapConverter.Game.IW4.PC.Readers;

internal sealed partial class Iw4PcZone
{
    private XAnimPartsAsset ReadAnimation(int p)
    {
        string? name = String(p);
        byte[] pcBuckets = Bytes(p + 0x11, 10).ToArray();
        int nameCount = pcBuckets[9];
        int names = ArrayAt(p + 0x30, nameCount, 2, 2);
        var nameRows = new ScriptStringReference[nameCount];
        for (int i = 0; i < nameCount; i++) nameRows[i] = ScriptName(names + 2 * i);
        int notifyCount = B(p + 0x1B);
        int notify = ArrayAt(p + 0x50, notifyCount, XAnimNotifyInfo.SerializedSize);
        var notifies = new XAnimNotifyInfo[notifyCount];
        for (int i = 0; i < notifyCount; i++)
        {
            int n = notify + i * XAnimNotifyInfo.SerializedSize;
            notifies[i] = new XAnimNotifyInfo(ScriptName(n), F32(n + 4));
        }
        int frames = U16(p + 0xE);
        int delta = ArrayAt(p + 0x54, 1, XAnimDeltaPart.SerializedSize);
        XAnimDeltaPart? deltaPart = delta == 0 ? null : new XAnimDeltaPart
        {
            Trans = ReadPcTrans(delta, frames), Quat2 = ReadPcQuat2(delta + 4, frames),
            Quat = ReadPcQuat(delta + 8, frames)
        };
        int byteCount = U16(p + 4);
        int shortCount = U16(p + 6);
        int intCount = U16(p + 8);
        int randomShortCount = I32(p + 0x20);
        int randomByteCount = U16(p + 0xA);
        int randomIntCount = U16(p + 0xC);
        int byteBase = ArrayAt(p + 0x34, byteCount, 1, 1);
        int shortBase = ArrayAt(p + 0x38, shortCount, 2, 2);
        int intBase = ArrayAt(p + 0x3C, intCount, 4);
        int randomShortBase = ArrayAt(p + 0x40, randomShortCount, 2, 2);
        int randomByteBase = ArrayAt(p + 0x44, randomByteCount, 1, 1);
        int randomIntBase = ArrayAt(p + 0x48, randomIntCount, 4);
        int indexCount = I32(p + 0x24);
        bool byteIndices = frames < 256;
        int indexBase = ArrayAt(p + 0x4C, indexCount, byteIndices ? 1 : 2, byteIndices ? 1 : 2);
        var shortRows = new short[shortCount];
        for (int i = 0; i < shortCount; i++) shortRows[i] = I16(shortBase + 2 * i);
        var intRows = new int[intCount];
        for (int i = 0; i < intCount; i++) intRows[i] = I32(intBase + 4 * i);
        var randomShortRows = new short[randomShortCount];
        for (int i = 0; i < randomShortCount; i++) randomShortRows[i] = I16(randomShortBase + 2 * i);
        var randomIntRows = new int[randomIntCount];
        for (int i = 0; i < randomIntCount; i++) randomIntRows[i] = I32(randomIntBase + 4 * i);
        var indexRows = new ushort[indexCount];
        for (int i = 0; i < indexCount; i++) indexRows[i] = byteIndices ? B(indexBase + i) : U16(indexBase + 2 * i);
        var (ps3Buckets, ps3Shorts, ps3RandomShorts) =
            Iw4PcAnimationRules.PackRotations(name, frames, pcBuckets, shortRows, randomShortRows);
        return new XAnimPartsAsset { Name = name, DataByteCount = (ushort)byteCount, DataShortCount = (ushort)ps3Shorts.Length,
            DataIntCount = (ushort)intCount, RandomDataByteCount = (ushort)randomByteCount,
            RandomDataIntCount = (ushort)randomIntCount, NumFrames = (ushort)frames, Flags = B(p + 0x10),
            DeltaFlags = pcBuckets[0], BoneCounts = ps3Buckets, BoneNameCount = (byte)nameCount,
            NotifyCount = (byte)notifyCount, AssetType = (XAnimAssetType)B(p + 0x1C), Pad1F = B(p + 0x1D),
            RandomDataShortCount = ps3RandomShorts.Length, IndexCount = indexCount, Framerate = F32(p + 0x28),
            Frequency = F32(p + 0x2C), Names = nameRows, Notify = notifies, DeltaPart = deltaPart,
            PackedDataStreams = new XAnimPackedDataStreams
            {
                QuantizedBytes = byteBase == 0 ? [] : Bytes(byteBase, byteCount).ToArray(),
                QuantizedShorts = ps3Shorts, QuantizedInts = intRows, RandomizedQuantizedShorts = ps3RandomShorts,
                RandomizedQuantizedBytes = randomByteBase == 0 ? [] : Bytes(randomByteBase, randomByteCount).ToArray(),
                RandomizedQuantizedInts = randomIntRows
            }, Indices = new XAnimFrameIndexStream { FrameIndices = indexRows,
                EncodedByteCount = indexCount * (byteIndices ? 1 : 2), IsByteEncoded = byteIndices } };
    }

    private XAnimDynamicFrames PcDynamic(int frameCount, int numFrames)
    {
        bool bytes = numFrames < 256;
        int size = checked(frameCount * (bytes ? 1 : 2));
        int p = Take(size, bytes ? 1 : 2);
        var indices = new ushort[frameCount];
        for (int i = 0; i < frameCount; i++) indices[i] = bytes ? B(p + i) : U16(p + 2 * i);
        return new XAnimDynamicFrames { FrameIndices = indices, EncodedByteCount = size };
    }

    // These unions have variable wire sizes. Dynamic frame indices immediately
    // follow the last pointer, replacing the C struct's one-element array.
    private int DeltaHeader(int field, int fixedSize, int animatedSize)
    {
        if (U32(field) == 0) return 0;
        if (U32(field) != Following)
            throw new NotSupportedException("Shared IW4 PC animation delta headers are unsupported.");
        return Take(U16(position) == 0 ? fixedSize : animatedSize);
    }

    private XAnimPartTrans? ReadPcTrans(int field, int numFrames)
    {
        int t = DeltaHeader(field, 16, 32);
        if (t == 0) return null;
        int size = U16(t);
        if (size == 0) return new XAnimPartTrans { Size = 0, SmallTrans = B(t + 2), Pad3 = B(t + 3),
            Frame0 = new XAnimPartTransFrame0(F32(t + 4), F32(t + 8), F32(t + 12)) };
        int count = size + 1;
        var indices = PcDynamic(count, numFrames);
        bool small = B(t + 2) != 0;
        int raw = ArrayAt(t + 0x1C, count, small ? 3 : 6, small ? 1 : 4);
        XAnimTransFramePayload payload;
        if (small)
        {
            var values = new SmallXAnimTransFrame[count];
            for (int i = 0; i < count; i++) values[i] = new SmallXAnimTransFrame(B(raw + 3 * i), B(raw + 3 * i + 1), B(raw + 3 * i + 2));
            payload = new SmallXAnimTransFramePayload { Frames = values };
        }
        else
        {
            var values = new LargeXAnimTransFrame[count];
            for (int i = 0; i < count; i++) values[i] = new LargeXAnimTransFrame(I16(raw + 6 * i), I16(raw + 6 * i + 2), I16(raw + 6 * i + 4));
            payload = new LargeXAnimTransFramePayload { Frames = values };
        }
        return new XAnimPartTrans { Size = (ushort)size, SmallTrans = B(t + 2), Pad3 = B(t + 3),
            Frames = new XAnimPartTransFrames { Mins = Vec(t + 4), Size = Vec(t + 16),
                DynamicFrames = indices, FramePayload = payload } };
    }

    private XAnimDeltaPartQuat2? ReadPcQuat2(int field, int numFrames)
    {
        int q = DeltaHeader(field, 8, 8);
        if (q == 0) return null;
        int size = U16(q);
        if (size == 0) return new XAnimDeltaPartQuat2 { Frame0 = new XQuat2(I16(q + 4), I16(q + 6)),
            Pad2 = B(q + 2), Pad3 = B(q + 3) };
        int count = size + 1;
        var indices = PcDynamic(count, numFrames);
        int raw = ArrayAt(q + 4, count, XQuat2.SerializedSize);
        var rows = new XQuat2[count];
        for (int i = 0; i < count; i++) rows[i] = new XQuat2(I16(raw + 4 * i), I16(raw + 4 * i + 2));
        return new XAnimDeltaPartQuat2 { Size = (ushort)size, Pad2 = B(q + 2), Pad3 = B(q + 3),
            Frames = new XAnimDeltaPartQuatDataFrames2 { FrameCount = count, DynamicFrames = indices,
                DynamicIndexByteCount = indices.EncodedByteCount, Frames = rows } };
    }

    private XAnimDeltaPartQuat? ReadPcQuat(int field, int numFrames)
    {
        int q = DeltaHeader(field, 12, 8);
        if (q == 0) return null;
        int size = U16(q);
        if (size == 0) return new XAnimDeltaPartQuat { Frame0 = new XQuat(I16(q + 4), I16(q + 6), I16(q + 8), I16(q + 10)),
            Pad2 = B(q + 2), Pad3 = B(q + 3) };
        int count = size + 1;
        var indices = PcDynamic(count, numFrames);
        int raw = ArrayAt(q + 4, count, XQuat.SerializedSize);
        var rows = new XQuat[count];
        for (int i = 0; i < count; i++) rows[i] = new XQuat(I16(raw + 8 * i), I16(raw + 8 * i + 2),
            I16(raw + 8 * i + 4), I16(raw + 8 * i + 6));
        return new XAnimDeltaPartQuat { Size = (ushort)size, Pad2 = B(q + 2), Pad3 = B(q + 3),
            Frames = new XAnimDeltaPartQuatDataFrames { FrameCount = count, DynamicFrames = indices,
                DynamicIndexByteCount = indices.EncodedByteCount, Frames = rows } };
    }
}
