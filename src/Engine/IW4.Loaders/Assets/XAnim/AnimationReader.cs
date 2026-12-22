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
    protected override XAnimPartsAsset? HandleUnresolvedReference(
        XPointerReference pointer, DbLoadExecutionContext context, bool requireAsset) =>
        requireAsset ? base.HandleUnresolvedReference(pointer, context, requireAsset) : null;

    protected override XAnimPartsAsset ReadBody(
        FastFileCursor cursor, XBlockAddress expectedRootAddress, DbLoadExecutionContext context)
    {
        const int length = XAnimPartsAsset.SerializedSize;
        var offset = cursor.Offset;
        var bytes = context.Blocks.Load(cursor, length, out XBlockAddress start);
        if (start != expectedRootAddress)
            throw new InvalidDataException($"XAnim pointer patched to {expectedRootAddress}, but root loaded at {start}.");

        var c = new FastFileCursor(bytes, start);
        var data = new Payload(cursor, context);
        var name = data.Pointer<string>(c);
        var (b, s, i) = (c.ReadUInt16(), c.ReadUInt16(), c.ReadUInt16());
        var (rb, ri, frames) = (c.ReadUInt16(), c.ReadUInt16(), c.ReadUInt16());
        var (flags, first) = (c.ReadByte(), c.ReadByte());
        var counts = c.ReadBytes(10);
        var (bones, events, type, pad) = (c.ReadByte(), c.ReadByte(), c.ReadByte(), c.ReadByte());
        var (rs, indices) = (c.ReadInt32(), c.ReadInt32());
        var (rate, freq) = (c.ReadSingle(), c.ReadSingle());
        var names = data.Pointer<ushort[]>(c);
        var (pb, ps, pi) = (data.Pointer<byte[]>(c), data.Pointer<short[]>(c), data.Pointer<int[]>(c));
        var (prs, prb, pri) = (data.Pointer<short[]>(c), data.Pointer<byte[]>(c), data.Pointer<int[]>(c));
        var times = data.Pointer<object>(c);
        var notify = data.Pointer<XAnimNotifyInfo[]>(c);
        var delta = data.Pointer<XAnimDeltaPart>(c);
        if (c.Offset != length)
            throw new InvalidDataException($"XAnimParts consumed 0x{c.Offset:X} bytes instead of 0x{length:X}.");

        data.Width = frames < 256 ? 1 : 2;
        context.Blocks.Push(XFileBlockType.LARGE);
        try
        {
            return new XAnimPartsAsset
            {
                Offset = offset, RuntimeAddress = start, NamePointer = name,
                DataByteCount = b, DataShortCount = s, DataIntCount = i,
                RandomDataByteCount = rb, RandomDataIntCount = ri, RandomDataShortCount = rs,
                NumFrames = frames, Flags = flags, DeltaFlags = first, BoneCounts = counts,
                BoneNameCount = bones, NotifyCount = events, AssetType = (XAnimAssetType)type, Pad1F = pad,
                IndexCount = indices, Framerate = rate, Frequency = freq,
                NamesPointer = names, NotifyPointer = notify, DeltaPartPointer = delta, IndicesPointer = times,
                DataBytePointer = pb, DataShortPointer = ps, DataIntPointer = pi,
                RandomDataBytePointer = prb, RandomDataShortPointer = prs, RandomDataIntPointer = pri,

                Name = context.PointerReader.LoadXString(cursor, name),
                Names = data.Strings(names.Untyped, bones, 2, static (key, _) => key),
                Notify = data.Strings(notify.Untyped, events, 8, static (key, src) => new XAnimNotifyInfo(key, src.ReadSingle())),
                DeltaPart = data.Delta(delta.Untyped),
                PackedDataStreams = new()
                {
                    QuantizedBytes = data.Raw(pb.Untyped, b, 1, "XAnimParts.DataByte"),
                    QuantizedShorts = data.Series(ps.Untyped, s, 2, "XAnimParts.DataShort", Signed),
                    QuantizedInts = data.Series(pi.Untyped, i, 4, "XAnimParts.DataInt", static src => src.ReadInt32()),
                    RandomizedQuantizedShorts = data.Series(prs.Untyped, rs, 2, "XAnimParts.RandomDataShort", Signed),
                    RandomizedQuantizedBytes = data.Raw(prb.Untyped, rb, 1, "XAnimParts.RandomDataByte"),
                    RandomizedQuantizedInts = data.Series(pri.Untyped, ri, 4, "XAnimParts.RandomDataInt", static src => src.ReadInt32())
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

    static T[] Decode<T>(byte[] bytes, int count, Func<FastFileCursor, T> read)
    {
        var items = new T[count];
        var src = new FastFileCursor(bytes);
        for (int n = 0; n < count; ++n) items[n] = read(src);
        return items;
    }

    ref struct Payload(FastFileCursor cursor, DbLoadExecutionContext context)
    {
        FastFileCursor input = cursor;
        DbLoadExecutionContext db = context;
        public int Width;

        XBlockAddress Patch(XPointerReference p, int bytes, int alignment, string label)
        {
            switch (p.Type)
            {
                case PointerType.Inline:
                    return db.PointerReader.PatchInlinePointerCell(p, alignment);
                case PointerType.Offset:
                    db.PointerReader.ValidateOffsetPointerRange(p, bytes, label);
                    return p.PackedAddress ?? throw new InvalidDataException($"Offset pointer 0x{p.Raw:X8} has no packed address for {label}.");
                default:
                    throw new NotSupportedException($"XAnim {label} pointer 0x{p.Raw:X8} uses unsupported source sentinel {p.Type}.");
            }
        }

        public byte[] Raw(XPointerReference p, int length, int alignment, string label)
        {
            if (length < 0) throw new InvalidDataException($"Invalid negative byte count {length} for {label}.");
            if (p.Type == PointerType.Null) return [];
            Patch(p, length, alignment, label);
            return db.Blocks.Load(input, length);
        }

        public T[] Series<T>(XPointerReference p, int count, int stride, string field, Func<FastFileCursor, T> read) =>
            Decode(Raw(p, checked(count * stride), stride, field), count, read);

        public T[] Strings<T>(XPointerReference p, byte count, int stride, Func<ScriptStringReference, FastFileCursor, T> make)
        {
            if (count == 0 || p.Type == PointerType.Null) return [];
            bool eventName = stride == 8;
            var start = Patch(p, stride * count, eventName ? 4 : 2, eventName ? "XAnimNotifyInfo[]" : "XAnimParts.Names");
            var src = new FastFileCursor(db.Blocks.Load(input, count * stride), start);
            var result = new T[count];
            for (int n = 0; n < count; n++)
            {
                var cell = start.Add(n * stride);
                var label = eventName ? $"XAnimParts.Notify[{n}].Name" : $"XAnimParts.Names[{n}]";
                var key = db.ZoneScriptStrings.Resolve(src.ReadUInt16(), cell, label);
                db.Blocks.WriteUInt16(cell, key.RuntimeHandle.Value);
                if (eventName) src.Skip(2);
                result[n] = make(key, src);
            }
            return result;
        }

        ushort[] Indices(byte[] bytes, int count) => Width == 1
            ? Decode(bytes, count, static c => (ushort)c.ReadByte())
            : Decode(bytes, count, static c => c.ReadUInt16());

        public XAnimFrameIndexStream Times(XPointerReference p, int count)
        {
            var buffer = Raw(p, checked(Width * count), Width, "XAnimIndices");
            return new() { IsByteEncoded = Width == 1, EncodedByteCount = buffer.Length, FrameIndices = Indices(buffer, count) };
        }

        XAnimDynamicFrames Dynamic(int count)
        {
            var raw = db.Blocks.Load(input, checked(count * Width));
            return new() { FrameIndices = Indices(raw, count), EncodedByteCount = raw.Length };
        }

        FastFileCursor Inline(int length)
        {
            var block = db.Blocks.Load(input, length, out XBlockAddress address);
            return new(block, address);
        }

        public XPointer<T> Pointer<T>(FastFileCursor src) => db.PointerReader.ReadDeferredPointer<T>(src, XPointerResolutionMode.Direct);

        public XAnimDeltaPart? Delta(XPointerReference p)
        {
            if (p.Type == PointerType.Null) return null;
            var start = Patch(p, 12, 4, "XAnimDeltaPart");
            var src = new FastFileCursor(db.Blocks.Load(input, 12), start);
            var t = Pointer<XAnimPartTrans>(src);
            var xy = Pointer<XAnimDeltaPartQuat2>(src);
            var q = Pointer<XAnimDeltaPartQuat>(src);
            return new()
            {
                TransPointer = t, Quat2Pointer = xy, QuatPointer = q,
                Trans = Translation(t.Untyped), Quat2 = Two(xy.Untyped), Quat = Four(q.Untyped)
            };
        }

        (ushort, byte, byte) Header(XPointerReference p, string label)
        {
            var location = Patch(p, 4, 4, label);
            var src = new FastFileCursor(db.Blocks.Load(input, 4), location);
            return (src.ReadUInt16(), src.ReadByte(), src.ReadByte());
        }

        XAnimPartTrans? Translation(XPointerReference p)
        {
            if (p.Type == PointerType.Null) return null;
            var (size, small, pad) = Header(p, "XAnimPartTrans");
            if (size == 0)
            {
                var v = Vector(new FastFileCursor(db.Blocks.Load(input, 12)));
                return new() { SmallTrans = small, Pad3 = pad, Frame0 = new(v.X, v.Y, v.Z) };
            }

            int count = size + 1;
            var src = Inline(28);
            var (min, range) = (Vector(src), Vector(src));
            var ptr = Pointer<byte[]>(src);
            var times = Dynamic(count);
            var bytes = Raw(ptr.Untyped, count * (small == 0 ? 6 : 3), small == 0 ? 4 : 1, "XAnimPartTransFrames.Frames");
            XAnimTransFramePayload payload = bytes.Length == 0 ? new EmptyXAnimTransFramePayload() :
                small == 0 ? new LargeXAnimTransFramePayload
                {
                    Frames = Decode(bytes, count, static c => new LargeXAnimTransFrame(Signed(c), Signed(c), Signed(c)))
                } : new SmallXAnimTransFramePayload
                {
                    Frames = Decode(bytes, count, static c => new SmallXAnimTransFrame(c.ReadByte(), c.ReadByte(), c.ReadByte()))
                };
            return new()
            {
                Size = size, SmallTrans = small, Pad3 = pad,
                Frames = new() { Mins = min, Size = range, FramesPointer = ptr, DynamicFrames = times, FramePayload = payload }
            };
        }

        (XPointer<T[]>, XAnimDynamicFrames, T[]) Keys<T>(int count, int stride, string field, Func<FastFileCursor,T> read)
        {
            var ptr = Pointer<T[]>(Inline(4));
            var times = Dynamic(count);
            return (ptr, times, Decode(Raw(ptr.Untyped, count * stride, 4, field), count, read));
        }

        XAnimDeltaPartQuat2? Two(XPointerReference p)
        {
            if (p.Type == PointerType.Null) return null;
            var (size, a, b) = Header(p, "XAnimDeltaPartQuat2");
            if (size == 0) return new() { Pad2 = a, Pad3 = b, Frame0 = Pair(new(db.Blocks.Load(input, 4))) };
            var (ptr, times, values) = Keys(size + 1, 4, "XAnimDeltaPartQuatDataFrames2.Frames", Pair);
            return new()
            {
                Size = size, Pad2 = a, Pad3 = b,
                Frames = new() { FramesPointer = ptr, FrameCount = values.Length, DynamicFrames = times,
                    DynamicIndexByteCount = times.EncodedByteCount, Frames = values }
            };
        }

        XAnimDeltaPartQuat? Four(XPointerReference p)
        {
            if (p.Type == PointerType.Null) return null;
            var (size, a, b) = Header(p, "XAnimDeltaPartQuat");
            if (size == 0) return new() { Pad2 = a, Pad3 = b, Frame0 = Rotation(new(db.Blocks.Load(input, 8))) };
            var (ptr, times, values) = Keys(size + 1, 8, "XAnimDeltaPartQuatDataFrames.Frames", Rotation);
            return new()
            {
                Size = size, Pad2 = a, Pad3 = b,
                Frames = new() { FramesPointer = ptr, FrameCount = values.Length, DynamicFrames = times,
                    DynamicIndexByteCount = times.EncodedByteCount, Frames = values }
            };
        }
    }
}
