using System.Buffers.Binary;
using IW4.Game.Assets.XAnim;
using IW4.Game.IO;
using IW4.Game.Math;
using IW4.Game.Pointers;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;
using IW4.Loaders.Database;

namespace IW4.Loaders.Assets.XAnim;

public sealed class XAnimPartsLoader() : XAssetLoader<XAnimPartsAsset>(XAssetType.XAnim, XAnimPartsAsset.SerializedSize, "XAnimParts")
{
    static readonly string[] BoneNameLabels = CreateStringLabels(false);
    static readonly string[] NotifyNameLabels = CreateStringLabels(true);

    static string[] CreateStringLabels(bool notification)
    {
        var labels = new string[byte.MaxValue];
        for (int index = 0; index < labels.Length; index++)
            labels[index] = notification ? $"XAnimParts.Notify[{index}].Name" : $"XAnimParts.Names[{index}]";
        return labels;
    }

    protected override XAnimPartsAsset? HandleUnresolvedReference(
        XPointerReference pointer, DbLoadExecutionContext context, bool requireAsset) =>
        requireAsset ? base.HandleUnresolvedReference(pointer, context, requireAsset) : null;

    protected override XAnimPartsAsset ReadBody(
        FastFileCursor cursor, XBlockAddress expectedRootAddress, DbLoadExecutionContext context)
    {
        const int length = XAnimPartsAsset.SerializedSize;
        var offset = cursor.Offset;
        var bytes = context.Blocks.LoadBorrowed(cursor, length, out XBlockAddress start);
        if (start != expectedRootAddress)
            throw new InvalidDataException($"XAnim pointer patched to {expectedRootAddress}, but root loaded at {start}.");

        var header = new FastFileCursor(bytes, start);
        var data = new Payload(cursor, context);
        var name = data.Pointer<string>(header);
        var (byteCount, shortCount, intCount) = (header.ReadUInt16(), header.ReadUInt16(), header.ReadUInt16());
        var (randomByteCount, randomIntCount, frames) = (header.ReadUInt16(), header.ReadUInt16(), header.ReadUInt16());
        var (flags, first) = (header.ReadByte(), header.ReadByte());
        var counts = header.ReadBytes(10);
        var (bones, events, type, pad) = (header.ReadByte(), header.ReadByte(), header.ReadByte(), header.ReadByte());
        var (randomShortCount, indices) = (header.ReadInt32(), header.ReadInt32());
        var (frameRate, frequency) = (header.ReadSingle(), header.ReadSingle());
        var names = data.Pointer<ushort[]>(header);
        var (bytePointer, shortPointer, intPointer) =
            (data.Pointer<byte[]>(header), data.Pointer<short[]>(header), data.Pointer<int[]>(header));
        var (randomShortPointer, randomBytePointer, randomIntPointer) =
            (data.Pointer<short[]>(header), data.Pointer<byte[]>(header), data.Pointer<int[]>(header));
        var times = data.Pointer<object>(header);
        var notify = data.Pointer<XAnimNotifyInfo[]>(header);
        var delta = data.Pointer<XAnimDeltaPart>(header);
        if (header.Offset != length)
            throw new InvalidDataException($"XAnimParts consumed 0x{header.Offset:X} bytes instead of 0x{length:X}.");

        data.Width = frames < 256 ? 1 : 2;
        context.Blocks.Push(XFileBlockType.LARGE);
        try
        {
            return new XAnimPartsAsset
            {
                Offset = offset, RuntimeAddress = start, NamePointer = name,
                DataByteCount = byteCount, DataShortCount = shortCount, DataIntCount = intCount,
                RandomDataByteCount = randomByteCount, RandomDataIntCount = randomIntCount, RandomDataShortCount = randomShortCount,
                NumFrames = frames, Flags = flags, DeltaFlags = first, BoneCounts = counts,
                BoneNameCount = bones, NotifyCount = events, AssetType = (XAnimAssetType)type, Pad1F = pad,
                IndexCount = indices, Framerate = frameRate, Frequency = frequency,
                NamesPointer = names, NotifyPointer = notify, DeltaPartPointer = delta, IndicesPointer = times,
                DataBytePointer = bytePointer, DataShortPointer = shortPointer, DataIntPointer = intPointer,
                RandomDataBytePointer = randomBytePointer,
                RandomDataShortPointer = randomShortPointer,
                RandomDataIntPointer = randomIntPointer,

                Name = context.PointerReader.LoadXString(cursor, name),
                Names = data.Strings(names.Untyped, bones, 2, static (key, _) => key),
                Notify = data.Strings(notify.Untyped, events, 8, static (key, src) => new XAnimNotifyInfo(key, src.ReadSingle())),
                DeltaPart = data.Delta(delta.Untyped),
                PackedDataStreams = new()
                {
                    QuantizedBytes = data.Bytes(bytePointer.Untyped, byteCount, "XAnimParts.DataByte"),
                    QuantizedShorts = data.Series(shortPointer.Untyped, shortCount, 2, "XAnimParts.DataShort", Signed),
                    QuantizedInts = data.Series(intPointer.Untyped, intCount, 4, "XAnimParts.DataInt", static src => src.ReadInt32()),
                    RandomizedQuantizedShorts = data.Series(randomShortPointer.Untyped, randomShortCount, 2,
                        "XAnimParts.RandomDataShort", Signed),
                    RandomizedQuantizedBytes = data.Bytes(randomBytePointer.Untyped, randomByteCount,
                        "XAnimParts.RandomDataByte"),
                    RandomizedQuantizedInts = data.Series(randomIntPointer.Untyped, randomIntCount, 4,
                        "XAnimParts.RandomDataInt", static src => src.ReadInt32())
                },
                Indices = data.Times(times.Untyped, indices)
            };
        }
        finally { context.Blocks.Pop(); }
    }

    static short Signed(FastFileCursor src) => unchecked((short)src.ReadUInt16());
    static XQuat2 Pair(FastFileCursor src) => new(Signed(src), Signed(src));
    static XQuat Rotation(FastFileCursor src) => new(Signed(src), Signed(src), Signed(src), Signed(src));
    static Vec3 Vector(FastFileCursor src) => new(src.ReadSingle(), src.ReadSingle(), src.ReadSingle());

    ref struct Payload(FastFileCursor cursor, DbLoadExecutionContext context)
    {
        FastFileCursor input = cursor;
        DbLoadExecutionContext db = context;
        public int Width;

        XBlockAddress Patch(XPointerReference pointer, int bytes, int alignment, string label)
        {
            switch (pointer.Type)
            {
                case PointerType.Inline:
                    return db.PointerReader.PatchInlinePointerCell(pointer, alignment);
                case PointerType.Offset:
                    db.PointerReader.ValidateOffsetPointerRange(pointer, bytes, label);
                    return pointer.PackedAddress ?? throw new InvalidDataException($"Offset pointer 0x{pointer.Raw:X8} has no packed address for {label}.");
                default:
                    throw new NotSupportedException($"XAnim {label} pointer 0x{pointer.Raw:X8} uses unsupported source sentinel {pointer.Type}.");
            }
        }

        public IReadOnlyList<byte> Bytes(XPointerReference pointer, int length, string label) =>
            DbStreamState.ReadOnlyBytes(Raw(pointer, length, 1, label, retain: true));

        ReadOnlyMemory<byte> Raw(XPointerReference pointer, int length, int alignment, string label, bool retain = false)
        {
            if (length < 0) throw new InvalidDataException($"Invalid negative byte count {length} for {label}.");
            if (pointer.Type == PointerType.Null) return default;
            Patch(pointer, length, alignment, label);
            return db.Blocks.LoadPayload(input, length, retain);
        }

        public IReadOnlyList<T> Series<T>(XPointerReference pointer, int count, int stride, string field, Func<FastFileCursor, T> read) =>
            DependencyArray<T>.Read(Raw(pointer, checked(count * stride), stride, field), count, read);

        public T[] Strings<T>(XPointerReference pointer, byte count, int stride, Func<ScriptStringReference, FastFileCursor, T> make)
        {
            if (count == 0 || pointer.Type == PointerType.Null) return [];
            bool eventName = stride == 8;
            int length = stride * count;
            var start = Patch(pointer, length, eventName ? 4 : 2, eventName ? "XAnimNotifyInfo[]" : "XAnimParts.Names");
            var src = new FastFileCursor(db.Blocks.LoadBorrowed(input, length, out _), start);
            var result = new T[count];
            var labels = eventName ? NotifyNameLabels : BoneNameLabels;
            // Only inline bone names occupy a fresh, contiguous array of handles.
            // Keep the serialized window untouched and stage at most 255 ushorts.
            bool inlineBoneNames = !eventName && pointer.Type == PointerType.Inline;
            Span<byte> handles = inlineBoneNames ? stackalloc byte[length] : [];
            for (int index = 0; index < count; index++)
            {
                var cell = start.Add(index * stride);
                var key = db.ZoneScriptStrings.Resolve(src.ReadUInt16(), cell, labels[index]);
                if (inlineBoneNames) BinaryPrimitives.WriteUInt16BigEndian(handles[(index * stride)..], key.RuntimeHandle.Value);
                else db.Blocks.WriteUInt16(cell, key.RuntimeHandle.Value);
                if (eventName) src.Skip(2);
                result[index] = make(key, src);
            }
            if (inlineBoneNames) db.Blocks.WriteBytes(start, handles);
            return result;
        }

        IReadOnlyList<ushort> Indices(ReadOnlyMemory<byte> bytes, int count) => Width == 1
            ? DependencyArray<ushort>.Read(bytes, count, static row => row.ReadByte())
            : DependencyArray<ushort>.Read(bytes, count, static row => row.ReadUInt16());

        public XAnimFrameIndexStream Times(XPointerReference pointer, int count)
        {
            var buffer = Raw(pointer, checked(Width * count), Width, "XAnimIndices");
            return new() { IsByteEncoded = Width == 1, EncodedByteCount = buffer.Length, FrameIndices = Indices(buffer, count) };
        }

        XAnimDynamicFrames Dynamic(int count)
        {
            var raw = db.Blocks.LoadPayload(input, checked(count * Width), retain: false);
            return new() { FrameIndices = Indices(raw, count), EncodedByteCount = raw.Length };
        }

        FastFileCursor Inline(int length)
        {
            var block = db.Blocks.LoadBorrowed(input, length, out XBlockAddress address);
            return new(block, address);
        }

        public XPointer<T> Pointer<T>(FastFileCursor src) => db.PointerReader.ReadDeferredPointer<T>(src, XPointerResolutionMode.Direct);

        public XAnimDeltaPart? Delta(XPointerReference pointer)
        {
            if (pointer.Type == PointerType.Null) return null;
            var start = Patch(pointer, 12, 4, "XAnimDeltaPart");
            var deltaHeader = new FastFileCursor(db.Blocks.LoadBorrowed(input, 12, out _), start);
            var translationPointer = Pointer<XAnimPartTrans>(deltaHeader);
            var pairPointer = Pointer<XAnimDeltaPartQuat2>(deltaHeader);
            var rotationPointer = Pointer<XAnimDeltaPartQuat>(deltaHeader);
            return new()
            {
                TransPointer = translationPointer, Quat2Pointer = pairPointer, QuatPointer = rotationPointer,
                Trans = Translation(translationPointer.Untyped), Quat2 = Two(pairPointer.Untyped), Quat = Four(rotationPointer.Untyped)
            };
        }

        (ushort, byte, byte) Header(XPointerReference pointer, string label)
        {
            var location = Patch(pointer, 4, 4, label);
            var trackHeader = new FastFileCursor(db.Blocks.LoadBorrowed(input, 4, out _), location);
            return (trackHeader.ReadUInt16(), trackHeader.ReadByte(), trackHeader.ReadByte());
        }

        XAnimPartTrans? Translation(XPointerReference pointer)
        {
            if (pointer.Type == PointerType.Null) return null;
            var (size, small, pad) = Header(pointer, "XAnimPartTrans");
            if (size == 0)
            {
                var origin = Vector(new FastFileCursor(db.Blocks.LoadBorrowed(input, 12, out _)));
                return new() { SmallTrans = small, Pad3 = pad, Frame0 = new(origin.X, origin.Y, origin.Z) };
            }

            int count = size + 1;
            var frameHeader = Inline(28);
            var (min, range) = (Vector(frameHeader), Vector(frameHeader));
            var framesPointer = Pointer<byte[]>(frameHeader);
            var times = Dynamic(count);
            var bytes = Raw(framesPointer.Untyped, count * (small == 0 ? 6 : 3), small == 0 ? 4 : 1, "XAnimPartTransFrames.Frames");
            XAnimTransFramePayload payload = bytes.Length == 0 ? new EmptyXAnimTransFramePayload() :
                small == 0 ? new LargeXAnimTransFramePayload
                {
                    Frames = DependencyArray<LargeXAnimTransFrame>.Read(bytes, count, static row => new(Signed(row), Signed(row), Signed(row)))
                } : new SmallXAnimTransFramePayload
                {
                    Frames = DependencyArray<SmallXAnimTransFrame>.Read(bytes, count, static row => new(row.ReadByte(), row.ReadByte(), row.ReadByte()))
                };
            return new()
            {
                Size = size, SmallTrans = small, Pad3 = pad,
                Frames = new() { Mins = min, Size = range, FramesPointer = framesPointer, DynamicFrames = times, FramePayload = payload }
            };
        }

        (XPointer<T[]>, XAnimDynamicFrames, IReadOnlyList<T>) Keys<T>(int count, int stride, string field, Func<FastFileCursor,T> read)
        {
            var framesPointer = Pointer<T[]>(Inline(4));
            var times = Dynamic(count);
            return (framesPointer, times, DependencyArray<T>.Read(Raw(framesPointer.Untyped, count * stride, 4, field), count, read));
        }

        XAnimDeltaPartQuat2? Two(XPointerReference pointer)
        {
            if (pointer.Type == PointerType.Null) return null;
            var (size, pad2, pad3) = Header(pointer, "XAnimDeltaPartQuat2");
            if (size == 0) return new() { Pad2 = pad2, Pad3 = pad3, Frame0 = Pair(new(db.Blocks.LoadBorrowed(input, 4, out _))) };
            var (framesPointer, times, values) = Keys(size + 1, 4, "XAnimDeltaPartQuatDataFrames2.Frames", Pair);
            return new()
            {
                Size = size, Pad2 = pad2, Pad3 = pad3,
                Frames = new() { FramesPointer = framesPointer, FrameCount = values.Count, DynamicFrames = times,
                    DynamicIndexByteCount = times.EncodedByteCount, Frames = values }
            };
        }

        XAnimDeltaPartQuat? Four(XPointerReference pointer)
        {
            if (pointer.Type == PointerType.Null) return null;
            var (size, pad2, pad3) = Header(pointer, "XAnimDeltaPartQuat");
            if (size == 0) return new() { Pad2 = pad2, Pad3 = pad3, Frame0 = Rotation(new(db.Blocks.LoadBorrowed(input, 8, out _))) };
            var (framesPointer, times, values) = Keys(size + 1, 8, "XAnimDeltaPartQuatDataFrames.Frames", Rotation);
            return new()
            {
                Size = size, Pad2 = pad2, Pad3 = pad3,
                Frames = new() { FramesPointer = framesPointer, FrameCount = values.Count, DynamicFrames = times,
                    DynamicIndexByteCount = times.EncodedByteCount, Frames = values }
            };
        }
    }
}
