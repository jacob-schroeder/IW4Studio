using IW4.Game.Assets.XAnim;
using XPointerReference = IW4.Game.Pointers.XPointerReference;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;
using IW4.Linker.Contracts;

namespace IW4.Linker.Plans;

internal sealed class XAnimLinkPlan : AssetLinkPlan
{
    const XFileBlockType Large = XFileBlockType.LARGE;
    const string DeltaPath = "XAnimParts.DeltaPart";
    internal override LinkStorageSymbol Root { get; }

    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName, XAnimPartsAsset definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!originalSerializedName.StartsWith(','))
        {
            Check(definition);
            return new XAnimLinkPlan(key, originalSerializedName, definition, freeze);
        }

        if (!Empty(definition))
            throw new InvalidDataException("A comma-prefixed XAnim provider must have a zeroed reference body.");
        return ExternalAssetLinkPlan.Create(key, XAssetType.XAnim, originalSerializedName, freeze);
    }

    static bool Empty(XAnimPartsAsset a)
    {
        var data = a.PackedDataStreams ?? new();
        return a is { DataByteCount: 0, DataShortCount: 0, DataIntCount: 0, RandomDataByteCount: 0,
                RandomDataIntCount: 0, NumFrames: 0, Flags: 0, DeltaFlags: 0 }
            && (a.BoneCounts is { Count: 0 } || a.BoneCounts is { Count: 10 } && !a.BoneCounts.Any(b => b != 0))
            && a is { BoneNameCount: 0, NotifyCount: 0, AssetType: 0, Pad1F: 0, RandomDataShortCount: 0, IndexCount: 0 }
            && BitConverter.SingleToInt32Bits(a.Framerate) == 0 && BitConverter.SingleToInt32Bits(a.Frequency) == 0
            && a.Names.Count == 0 && a.Notify.Count == 0 && a.DeltaPart == null
            && data.QuantizedBytes.Count == 0 && data.QuantizedShorts.Count == 0 && data.QuantizedInts.Count == 0
            && data.RandomizedQuantizedShorts.Count == 0 && data.RandomizedQuantizedBytes.Count == 0
            && data.RandomizedQuantizedInts.Count == 0 && (a.Indices ?? new()).FrameIndices.Count == 0;
    }

    static T Need<T>(T? value, string path) where T : class =>
        value ?? throw new InvalidDataException($"XAnimParts.{path} cannot be null.");

    static void Check(XAnimPartsAsset a)
    {
        var counts = Need(a.BoneCounts, "BoneCounts");
        var bones = Need(a.Names, "Names");
        var events = Need(a.Notify, "Notify");
        var data = Need(a.PackedDataStreams, "PackedDataStreams");
        var times = Need(a.Indices, "Indices");
        if (counts.Count != 10) throw new InvalidDataException("XAnimParts requires exactly ten bone-count bytes.");

        static void Count(string name, int n, int actual)
        {
            if (n != actual || n < 0)
                throw new InvalidDataException($"XAnimParts.{name}Count ({n}) must equal its semantic element count ({actual}).");
        }

        Count("BoneName", a.BoneNameCount, bones.Count);
        Count("Notify", a.NotifyCount, events.Count);
        Count("DataByte", a.DataByteCount, data.QuantizedBytes.Count);
        Count("DataShort", a.DataShortCount, data.QuantizedShorts.Count);
        Count("DataInt", a.DataIntCount, data.QuantizedInts.Count);
        Count("RandomDataByte", a.RandomDataByteCount, data.RandomizedQuantizedBytes.Count);
        Count("RandomDataInt", a.RandomDataIntCount, data.RandomizedQuantizedInts.Count);
        Count("RandomDataShort", a.RandomDataShortCount, data.RandomizedQuantizedShorts.Count);
        Count("Index", a.IndexCount, times.FrameIndices.Count);

        for (int n = 0; n < bones.Count; ++n)
            if (bones[n] == null) throw new InvalidDataException($"XAnimParts.Names[{n}] cannot be null.");
        for (int n = 0; n < events.Count; ++n)
        {
            if (events[n] == null) throw new InvalidDataException($"XAnimParts.Notify[{n}] cannot be null.");
            if (events[n].Name == null) throw new InvalidDataException($"XAnimParts.Notify[{n}].Name cannot be null.");
        }

        void Bounds(IReadOnlyList<ushort> keys, string path)
        {
            if (a.NumFrames < 256 && keys.Any(t => t >= 256))
                throw new InvalidDataException($"{path} contains an index that cannot use the native byte encoding.");
        }

        bool Dynamic(string label, ushort size, object? single, object? sequence)
        {
            if (size != 0)
            {
                if (single == null && sequence != null) return true;
                throw new InvalidDataException($"Dynamic XAnim {label} requires Frames and no Frame0.");
            }
            if (single != null && sequence == null) return false;
            throw new InvalidDataException($"Size-zero XAnim {label} requires Frame0 and no dynamic frames.");
        }

        void Track(string channel, int count, XAnimDynamicFrames? keys, int? rotations = null)
        {
            if (rotations.HasValue && rotations != count)
                throw new InvalidDataException($"XAnim {channel.ToLowerInvariant()} frame count must equal Size + 1.");
            string path = $"{DeltaPath}.{channel}.DynamicFrames";
            if (keys == null) throw new InvalidDataException($"{path} cannot be null.");
            if (keys.FrameIndices.Count != count)
                throw new InvalidDataException($"{path} count must equal Size + 1.");
            Bounds(keys.FrameIndices, path);
        }

        Bounds(times.FrameIndices, "XAnimParts.Indices");
        if (a.DeltaPart is not { } delta) return;
        if (delta.Trans is { } t && Dynamic("translation", t.Size, t.Frame0, t.Frames))
        {
            int n = t.Size + 1;
            Track("Trans", n, t.Frames!.DynamicFrames);
            bool large = t.SmallTrans == 0;
            bool valid = large
                ? t.Frames.FramePayload is LargeXAnimTransFramePayload l && l.Frames.Count == n
                : t.Frames.FramePayload is SmallXAnimTransFramePayload s && s.Frames.Count == n;
            if (!valid)
                throw new InvalidDataException($"{(large ? "Large" : "Small")} XAnim translation payload count must equal Size + 1.");
        }
        if (delta.Quat2 is { } pair && Dynamic("quat2", pair.Size, pair.Frame0, pair.Frames))
            Track("Quat2", pair.Size + 1, pair.Frames!.DynamicFrames, pair.Frames.Frames.Count);
        if (delta.Quat is { } q && Dynamic("quat", q.Size, q.Frame0, q.Frames))
            Track("Quat", q.Size + 1, q.Frames!.DynamicFrames, q.Frames.Frames.Count);
    }

    static byte[] Encode<T>(IReadOnlyList<T> list, int stride, Action<LinkTemplateWriter,T> append)
    {
        var w = new LinkTemplateWriter(checked(stride * list.Count));
        for (int n = 0; n < list.Count; ++n) append(w, list[n]);
        return w.Complete();
    }

    static void Short(LinkTemplateWriter w, short n) => w.WriteUInt16(unchecked((ushort)n));
    static void Int(LinkTemplateWriter w, int n) => w.WriteInt32(n);
    static void Half(LinkTemplateWriter w, XQuat2 q)
    {
        Short(w, q.Value0);
        Short(w, q.Value1);
    }
    static void Full(LinkTemplateWriter w, XQuat q)
    {
        Short(w, q.Value0);
        Short(w, q.Value1);
        Short(w, q.Value2);
        Short(w, q.Value3);
    }

    static IEnumerable<LinkOperation> Children(LinkStorageSymbol owner, int start,
        params (int Offset, LinkStorageTarget? Target, string Name)[] refs)
    {
        foreach (var (offset, target, name) in refs)
            if (target is { } link) yield return DirectOperation(owner, start + offset, link, name);
    }

    XAnimLinkPlan(AssetKey key, string name, XAnimPartsAsset a, LinkAssetFreezeScope scope)
        : base(key, name, scope.FreezeProviderName(name, 0, "Asset.Name"))
    {
        var d = a.PackedDataStreams;
        var p = new Pack(scope, a.NumFrames < 256 ? 1 : 2);
        var names = p.Strings(a.NamesPointer.Untyped, a.Names, null);
        var notify = p.Strings(a.NotifyPointer.Untyped, null, a.Notify);
        var delta = p.Delta(a);
        var bytes = p.Array(a.DataBytePointer.Untyped, d.QuantizedBytes, "DataByte");
        var shorts = p.Numbers(a.DataShortPointer.Untyped, d.QuantizedShorts, 2, Short, "DataShort");
        var ints = p.Numbers(a.DataIntPointer.Untyped, d.QuantizedInts, 4, Int, "DataInt");
        var randomS = p.Numbers(a.RandomDataShortPointer.Untyped, d.RandomizedQuantizedShorts, 2, Short, "RandomDataShort");
        var randomB = p.Array(a.RandomDataBytePointer.Untyped, d.RandomizedQuantizedBytes, "RandomDataByte");
        var randomI = p.Numbers(a.RandomDataIntPointer.Untyped, d.RandomizedQuantizedInts, 4, Int, "RandomDataInt");
        var indices = p.Times(a.IndicesPointer.Untyped, a.Indices.FrameIndices);

        var w = new LinkTemplateWriter(XAnimPartsAsset.SerializedSize);
        w.Skip(4);
        w.WriteUInt16(a.DataByteCount);
        w.WriteUInt16(a.DataShortCount);
        w.WriteUInt16(a.DataIntCount);
        w.WriteUInt16(a.RandomDataByteCount);
        w.WriteUInt16(a.RandomDataIntCount);
        w.WriteUInt16(a.NumFrames);
        w.WriteByte(a.Flags);
        w.WriteByte(a.DeltaFlags);
        w.WriteBytes(a.BoneCounts.ToArray());
        w.WriteByte(a.BoneNameCount);
        w.WriteByte(a.NotifyCount);
        w.WriteByte((byte)a.AssetType);
        w.WriteByte(a.Pad1F);
        w.WriteInt32(a.RandomDataShortCount);
        w.WriteInt32(a.IndexCount);
        w.WriteSingle(a.Framerate);
        w.WriteSingle(a.Frequency);
        w.Skip(40);

        Root = LinkStorageSymbol.SourceBytes(XFileBlockType.TEMP, w.Complete(), 4, root =>
            Children(root, 0x30, (0, names, "XAnimParts.Names"), (32, notify, "XAnimParts.Notify"),
                (36, delta, DeltaPath), (4, bytes, "XAnimParts.DataByte"), (8, shorts, "XAnimParts.DataShort"),
                (12, ints, "XAnimParts.DataInt"), (16, randomS, "XAnimParts.RandomDataShort"),
                (20, randomB, "XAnimParts.RandomDataByte"), (24, randomI, "XAnimParts.RandomDataInt"),
                (28, indices, "XAnimParts.Indices")).Prepend(NameOperation(root, 0)));
    }

    sealed class Pack(LinkAssetFreezeScope scope, int width)
    {
        LinkStorageTarget Save(XPointerReference ptr, byte[] bytes, int alignment, string path) =>
            scope.FreezeStorage(ptr, bytes, Large, alignment, null, path);

        public LinkStorageTarget? Array(XPointerReference ptr, IReadOnlyList<byte> values, string label) =>
            values.Count == 0 ? null : Save(ptr, values.ToArray(), 1, "XAnimParts." + label);

        public LinkStorageTarget? Numbers<T>(XPointerReference ptr, IReadOnlyList<T> values, int stride,
            Action<LinkTemplateWriter,T> write, string label) =>
            values.Count == 0 ? null : Save(ptr, Encode(values, stride, write), stride, "XAnimParts." + label);

        byte[] Keys(IReadOnlyList<ushort> values) => width == 1
            ? Encode(values, 1, static (w, v) => w.WriteByte(checked((byte)v)))
            : Encode(values, 2, static (w, v) => w.WriteUInt16(v));

        public LinkStorageTarget? Times(XPointerReference ptr, IReadOnlyList<ushort> values) =>
            values.Count == 0 ? null : Save(ptr, Keys(values), width, "XAnimParts.Indices");

        public LinkStorageTarget? Strings(XPointerReference ptr, IReadOnlyList<ScriptStringReference>? names,
            IReadOnlyList<XAnimNotifyInfo>? events)
        {
            int count = names?.Count ?? events!.Count;
            if (count == 0) return null;
            int stride = events == null ? 2 : 8;
            string label = events == null ? "XAnimParts.Names" : "XAnimParts.Notify";
            byte[] bytes;
            if (events == null) bytes = new byte[checked(count * 2)];
            else
            {
                var w = new LinkTemplateWriter(checked(count * stride));
                for (int n = 0; n < count; ++n)
                {
                    w.Skip(4);
                    w.WriteSingle(events[n]?.Time ?? throw new InvalidDataException($"{label}[{n}] cannot be null."));
                }
                bytes = w.Complete();
            }
            return scope.FreezeStorage(ptr, bytes, Large, events == null ? 2 : 4,
                (owner, start) => Enumerable.Range(0, count).Select(n => new ScriptStringLinkOperation(
                    new LinkStorageCell(owner, checked(start + n * stride)),
                    events == null ? names![n] : events[n].Name,
                    events == null ? $"{label}[{n}]" : $"{label}[{n}].Name")), label);
        }

        public LinkStorageTarget? Delta(XAnimPartsAsset a)
        {
            if (a.DeltaPart is not { } d) return null;
            const string move = DeltaPath + ".Trans", pair = DeltaPath + ".Quat2", quat = DeltaPath + ".Quat";
            LinkStorageTarget? t = d.Trans is { } tr
                ? Track(move, d.TransPointer.Untyped, tr.Size, tr.SmallTrans, tr.Pad3, Translation(move, tr)) : null;
            LinkStorageTarget? r2 = d.Quat2 is { } xy
                ? Track(pair, d.Quat2Pointer.Untyped, xy.Size, xy.Pad2, xy.Pad3,
                    xy.Frames is { } h ? Sequence(pair, h.DynamicFrames, h.FramesPointer.Untyped, Encode(h.Frames, 4, Half))
                        : Single(Encode<XQuat2>([xy.Frame0!], 4, Half))) : null;
            LinkStorageTarget? r = d.Quat is { } rot
                ? Track(quat, d.QuatPointer.Untyped, rot.Size, rot.Pad2, rot.Pad3,
                    rot.Frames is { } q ? Sequence(quat, q.DynamicFrames, q.FramesPointer.Untyped, Encode(q.Frames, 8, Full))
                        : Single(Encode<XQuat>([rot.Frame0!], 8, Full))) : null;
            return scope.FreezeStorage(a.DeltaPartPointer.Untyped, new byte[12], Large, 4,
                (s, n) => Children(s, n, (0, t, move), (4, r2, pair), (8, r, quat)), DeltaPath);
        }

        LinkStorageTarget Track(string field, XPointerReference ptr, ushort size, byte a, byte b, LinkStorageSymbol child)
        {
            var w = new LinkTemplateWriter(4);
            w.WriteUInt16(size);
            w.WriteByte(a);
            w.WriteByte(b);
            var path = field + (size == 0 ? ".Frame0" : ".Frames");
            return scope.FreezeStorage(ptr, w.Complete(), Large, 4,
                (_, _) => [new MaterializeStorageLinkOperation(child, path)], field);
        }

        static LinkStorageSymbol Single(byte[] bytes) => LinkStorageSymbol.SourceBytes(Large, bytes, 4);

        LinkStorageSymbol Translation(string field, XAnimPartTrans t)
        {
            if (t.Frame0 is { } v)
            {
                var w = new LinkTemplateWriter(12);
                w.WriteSingle(v.X);
                w.WriteSingle(v.Y);
                w.WriteSingle(v.Z);
                return Single(w.Complete());
            }

            var f = t.Frames!;
            var header = new LinkTemplateWriter(28);
            foreach (var vec in new[] { f.Mins, f.Size })
            {
                header.WriteSingle(vec.X);
                header.WriteSingle(vec.Y);
                header.WriteSingle(vec.Z);
            }
            header.Skip(4);
            var bytes = f.FramePayload is SmallXAnimTransFramePayload small
                ? Encode(small.Frames, 3, static (w, x) => { w.WriteByte(x.X); w.WriteByte(x.Y); w.WriteByte(x.Z); })
                : Encode(((LargeXAnimTransFramePayload)f.FramePayload).Frames, 6,
                    static (w, x) => { Short(w, x.X); Short(w, x.Y); Short(w, x.Z); });
            return Sequence(field, f.DynamicFrames, f.FramesPointer.Untyped, bytes,
                t.SmallTrans == 0 ? 4 : 1, header.Complete());
        }

        LinkStorageSymbol Sequence(string channel, XAnimDynamicFrames keys, XPointerReference ptr,
            byte[] bytes, int alignment = 4, byte[]? header = null)
        {
            var path = channel + ".Frames.";
            var indices = LinkStorageSymbol.SourceBytes(Large, Keys(keys.FrameIndices), width);
            var payload = Save(ptr, bytes, alignment, path + "Payload");
            return LinkStorageSymbol.SourceBytes(Large, header ?? new byte[4], 4, owner => [
                new MaterializeStorageLinkOperation(indices, path + "DynamicFrames"),
                DirectOperation(owner, header == null ? 0 : 24, payload, path + "Payload")
            ]);
        }
    }
}
