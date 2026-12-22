using IW4.Game.Assets.XAnim;
using XPointerReference = IW4.Game.Pointers.XPointerReference;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;
using IW4.Linker.Contracts;

namespace IW4.Linker.Plans;

// Script-string cells bind through the zone-wide table. Packed streams are
// materialized from semantic data in their native traversal order.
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

    static bool Empty(XAnimPartsAsset animation)
    {
        var data = animation.PackedDataStreams ?? new();
        return animation is { DataByteCount: 0, DataShortCount: 0, DataIntCount: 0, RandomDataByteCount: 0,
                RandomDataIntCount: 0, NumFrames: 0, Flags: 0, DeltaFlags: 0 }
            && (animation.BoneCounts is { Count: 0 } || animation.BoneCounts is { Count: 10 } && !animation.BoneCounts.Any(count => count != 0))
            && animation is { BoneNameCount: 0, NotifyCount: 0, AssetType: 0, Pad1F: 0, RandomDataShortCount: 0, IndexCount: 0 }
            && BitConverter.SingleToInt32Bits(animation.Framerate) == 0 && BitConverter.SingleToInt32Bits(animation.Frequency) == 0
            && animation.Names.Count == 0 && animation.Notify.Count == 0 && animation.DeltaPart == null
            && data.QuantizedBytes.Count == 0 && data.QuantizedShorts.Count == 0 && data.QuantizedInts.Count == 0
            && data.RandomizedQuantizedShorts.Count == 0 && data.RandomizedQuantizedBytes.Count == 0
            && data.RandomizedQuantizedInts.Count == 0 && (animation.Indices ?? new()).FrameIndices.Count == 0;
    }

    static T Need<T>(T? value, string path) where T : class =>
        value ?? throw new InvalidDataException($"XAnimParts.{path} cannot be null.");

    static void Check(XAnimPartsAsset animation)
    {
        var counts = Need(animation.BoneCounts, "BoneCounts");
        var bones = Need(animation.Names, "Names");
        var events = Need(animation.Notify, "Notify");
        var data = Need(animation.PackedDataStreams, "PackedDataStreams");
        var times = Need(animation.Indices, "Indices");
        if (counts.Count != 10) throw new InvalidDataException("XAnimParts requires exactly ten bone-count bytes.");

        static void Count(string name, int declared, int actual)
        {
            if (declared != actual || declared < 0)
                throw new InvalidDataException($"XAnimParts.{name}Count ({declared}) must equal its semantic element count ({actual}).");
        }

        Count("BoneName", animation.BoneNameCount, bones.Count);
        Count("Notify", animation.NotifyCount, events.Count);
        Count("DataByte", animation.DataByteCount, data.QuantizedBytes.Count);
        Count("DataShort", animation.DataShortCount, data.QuantizedShorts.Count);
        Count("DataInt", animation.DataIntCount, data.QuantizedInts.Count);
        Count("RandomDataByte", animation.RandomDataByteCount, data.RandomizedQuantizedBytes.Count);
        Count("RandomDataInt", animation.RandomDataIntCount, data.RandomizedQuantizedInts.Count);
        Count("RandomDataShort", animation.RandomDataShortCount, data.RandomizedQuantizedShorts.Count);
        Count("Index", animation.IndexCount, times.FrameIndices.Count);

        for (int index = 0; index < bones.Count; ++index)
            if (bones[index] == null) throw new InvalidDataException($"XAnimParts.Names[{index}] cannot be null.");
        for (int index = 0; index < events.Count; ++index)
        {
            if (events[index] == null) throw new InvalidDataException($"XAnimParts.Notify[{index}] cannot be null.");
            if (events[index].Name == null) throw new InvalidDataException($"XAnimParts.Notify[{index}].Name cannot be null.");
        }

        void Bounds(IReadOnlyList<ushort> keys, string path)
        {
            if (animation.NumFrames < 256 && keys.Any(index => index >= 256))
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
        if (animation.DeltaPart is not { } delta) return;
        if (delta.Trans is { } translation && Dynamic("translation", translation.Size, translation.Frame0, translation.Frames))
        {
            int frameCount = translation.Size + 1;
            Track("Trans", frameCount, translation.Frames!.DynamicFrames);
            bool large = translation.SmallTrans == 0;
            bool valid = large
                ? translation.Frames.FramePayload is LargeXAnimTransFramePayload largePayload && largePayload.Frames.Count == frameCount
                : translation.Frames.FramePayload is SmallXAnimTransFramePayload smallPayload && smallPayload.Frames.Count == frameCount;
            if (!valid)
                throw new InvalidDataException($"{(large ? "Large" : "Small")} XAnim translation payload count must equal Size + 1.");
        }
        if (delta.Quat2 is { } pair && Dynamic("quat2", pair.Size, pair.Frame0, pair.Frames))
            Track("Quat2", pair.Size + 1, pair.Frames!.DynamicFrames, pair.Frames.Frames.Count);
        if (delta.Quat is { } rotation && Dynamic("quat", rotation.Size, rotation.Frame0, rotation.Frames))
            Track("Quat", rotation.Size + 1, rotation.Frames!.DynamicFrames, rotation.Frames.Frames.Count);
    }

    static byte[] Encode<T>(IReadOnlyList<T> list, int stride, Action<LinkTemplateWriter,T> append)
    {
        var writer = new LinkTemplateWriter(checked(stride * list.Count));
        for (int index = 0; index < list.Count; ++index) append(writer, list[index]);
        return writer.Complete();
    }

    static void Short(LinkTemplateWriter writer, short value) => writer.WriteUInt16(unchecked((ushort)value));
    static void Int(LinkTemplateWriter writer, int value) => writer.WriteInt32(value);
    static void Half(LinkTemplateWriter writer, XQuat2 quat)
    {
        Short(writer, quat.Value0);
        Short(writer, quat.Value1);
    }
    static void Full(LinkTemplateWriter writer, XQuat quat)
    {
        Short(writer, quat.Value0);
        Short(writer, quat.Value1);
        Short(writer, quat.Value2);
        Short(writer, quat.Value3);
    }

    static IEnumerable<LinkOperation> Children(LinkStorageSymbol owner, int start,
        params (int Offset, LinkStorageTarget? Target, string Name)[] refs)
    {
        foreach (var (offset, target, name) in refs)
            if (target is { } link) yield return DirectOperation(owner, start + offset, link, name);
    }

    XAnimLinkPlan(AssetKey key, string name, XAnimPartsAsset animation, LinkAssetFreezeScope scope)
        : base(key, name, scope.FreezeProviderName(name, 0, "Asset.Name"))
    {
        var streams = animation.PackedDataStreams;
        var pack = new Pack(scope, animation.NumFrames < 256 ? 1 : 2);
        var names = pack.Strings(animation.NamesPointer.Untyped, animation.Names, null);
        var notify = pack.Strings(animation.NotifyPointer.Untyped, null, animation.Notify);
        var delta = pack.Delta(animation);
        var bytes = pack.Array(animation.DataBytePointer.Untyped, streams.QuantizedBytes, "DataByte");
        var shorts = pack.Numbers(animation.DataShortPointer.Untyped, streams.QuantizedShorts, 2, Short, "DataShort");
        var ints = pack.Numbers(animation.DataIntPointer.Untyped, streams.QuantizedInts, 4, Int, "DataInt");
        var randomShorts = pack.Numbers(animation.RandomDataShortPointer.Untyped,
            streams.RandomizedQuantizedShorts, 2, Short, "RandomDataShort");
        var randomBytes = pack.Array(animation.RandomDataBytePointer.Untyped,
            streams.RandomizedQuantizedBytes, "RandomDataByte");
        var randomInts = pack.Numbers(animation.RandomDataIntPointer.Untyped,
            streams.RandomizedQuantizedInts, 4, Int, "RandomDataInt");
        var indices = pack.Times(animation.IndicesPointer.Untyped, animation.Indices.FrameIndices);

        var writer = new LinkTemplateWriter(XAnimPartsAsset.SerializedSize);
        writer.Skip(4);
        writer.WriteUInt16(animation.DataByteCount);
        writer.WriteUInt16(animation.DataShortCount);
        writer.WriteUInt16(animation.DataIntCount);
        writer.WriteUInt16(animation.RandomDataByteCount);
        writer.WriteUInt16(animation.RandomDataIntCount);
        writer.WriteUInt16(animation.NumFrames);
        writer.WriteByte(animation.Flags);
        writer.WriteByte(animation.DeltaFlags);
        writer.WriteBytes(animation.BoneCounts.ToArray());
        writer.WriteByte(animation.BoneNameCount);
        writer.WriteByte(animation.NotifyCount);
        writer.WriteByte((byte)animation.AssetType);
        writer.WriteByte(animation.Pad1F);
        writer.WriteInt32(animation.RandomDataShortCount);
        writer.WriteInt32(animation.IndexCount);
        writer.WriteSingle(animation.Framerate);
        writer.WriteSingle(animation.Frequency);
        writer.Skip(40);

        Root = LinkStorageSymbol.SourceBytes(XFileBlockType.TEMP, writer.Complete(), 4, root =>
            Children(root, 0x30, (0, names, "XAnimParts.Names"), (32, notify, "XAnimParts.Notify"),
                (36, delta, DeltaPath), (4, bytes, "XAnimParts.DataByte"), (8, shorts, "XAnimParts.DataShort"),
                (12, ints, "XAnimParts.DataInt"), (16, randomShorts, "XAnimParts.RandomDataShort"),
                (20, randomBytes, "XAnimParts.RandomDataByte"), (24, randomInts, "XAnimParts.RandomDataInt"),
                (28, indices, "XAnimParts.Indices")).Prepend(NameOperation(root, 0)));
    }

    sealed class Pack(LinkAssetFreezeScope scope, int width)
    {
        LinkStorageTarget Save(XPointerReference pointer, byte[] bytes, int alignment, string path) =>
            scope.FreezeStorage(pointer, bytes, Large, alignment, null, path);

        public LinkStorageTarget? Array(XPointerReference pointer, IReadOnlyList<byte> values, string label) =>
            values.Count == 0 ? null : Save(pointer, values.ToArray(), 1, "XAnimParts." + label);

        public LinkStorageTarget? Numbers<T>(XPointerReference pointer, IReadOnlyList<T> values, int stride,
            Action<LinkTemplateWriter,T> write, string label) =>
            values.Count == 0 ? null : Save(pointer, Encode(values, stride, write), stride, "XAnimParts." + label);

        byte[] Keys(IReadOnlyList<ushort> values) => width == 1
            ? Encode(values, 1, static (writer, value) => writer.WriteByte(checked((byte)value)))
            : Encode(values, 2, static (writer, value) => writer.WriteUInt16(value));

        public LinkStorageTarget? Times(XPointerReference pointer, IReadOnlyList<ushort> values) =>
            values.Count == 0 ? null : Save(pointer, Keys(values), width, "XAnimParts.Indices");

        public LinkStorageTarget? Strings(XPointerReference pointer, IReadOnlyList<ScriptStringReference>? names,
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
                var writer = new LinkTemplateWriter(checked(count * stride));
                for (int index = 0; index < count; ++index)
                {
                    writer.Skip(4);
                    writer.WriteSingle(events[index]?.Time ?? throw new InvalidDataException($"{label}[{index}] cannot be null."));
                }
                bytes = writer.Complete();
            }
            return scope.FreezeStorage(pointer, bytes, Large, events == null ? 2 : 4,
                (owner, start) => Enumerable.Range(0, count).Select(index => new ScriptStringLinkOperation(
                    new LinkStorageCell(owner, checked(start + index * stride)),
                    events == null ? names![index] : events[index].Name,
                    events == null ? $"{label}[{index}]" : $"{label}[{index}].Name")), label);
        }

        public LinkStorageTarget? Delta(XAnimPartsAsset animation)
        {
            if (animation.DeltaPart is not { } delta) return null;
            const string move = DeltaPath + ".Trans", pair = DeltaPath + ".Quat2", quat = DeltaPath + ".Quat";
            LinkStorageTarget? translationTarget = delta.Trans is { } translation
                ? Track(move, delta.TransPointer.Untyped, translation.Size, translation.SmallTrans, translation.Pad3,
                    Translation(move, translation))
                : null;
            LinkStorageTarget? pairTarget = delta.Quat2 is { } rotationPair
                ? Track(pair, delta.Quat2Pointer.Untyped, rotationPair.Size, rotationPair.Pad2, rotationPair.Pad3,
                    rotationPair.Frames is { } pairFrames
                        ? Sequence(pair, pairFrames.DynamicFrames, pairFrames.FramesPointer.Untyped,
                            Encode(pairFrames.Frames, 4, Half))
                        : Single(Encode<XQuat2>([rotationPair.Frame0!], 4, Half)))
                : null;
            LinkStorageTarget? rotationTarget = delta.Quat is { } rotation
                ? Track(quat, delta.QuatPointer.Untyped, rotation.Size, rotation.Pad2, rotation.Pad3,
                    rotation.Frames is { } quatFrames
                        ? Sequence(quat, quatFrames.DynamicFrames, quatFrames.FramesPointer.Untyped,
                            Encode(quatFrames.Frames, 8, Full))
                        : Single(Encode<XQuat>([rotation.Frame0!], 8, Full)))
                : null;
            return scope.FreezeStorage(animation.DeltaPartPointer.Untyped, new byte[12], Large, 4,
                (owner, start) => Children(owner, start,
                    (0, translationTarget, move), (4, pairTarget, pair), (8, rotationTarget, quat)), DeltaPath);
        }

        LinkStorageTarget Track(string field, XPointerReference pointer, ushort size, byte smallTransOrPad, byte pad3,
            LinkStorageSymbol child)
        {
            var writer = new LinkTemplateWriter(4);
            writer.WriteUInt16(size);
            writer.WriteByte(smallTransOrPad);
            writer.WriteByte(pad3);
            var path = field + (size == 0 ? ".Frame0" : ".Frames");
            return scope.FreezeStorage(pointer, writer.Complete(), Large, 4,
                (_, _) => [new MaterializeStorageLinkOperation(child, path)], field);
        }

        static LinkStorageSymbol Single(byte[] bytes) => LinkStorageSymbol.SourceBytes(Large, bytes, 4);

        LinkStorageSymbol Translation(string field, XAnimPartTrans translation)
        {
            if (translation.Frame0 is { } frame)
            {
                var writer = new LinkTemplateWriter(12);
                writer.WriteSingle(frame.X);
                writer.WriteSingle(frame.Y);
                writer.WriteSingle(frame.Z);
                return Single(writer.Complete());
            }

            var frames = translation.Frames!;
            var header = new LinkTemplateWriter(28);
            foreach (var vec in new[] { frames.Mins, frames.Size })
            {
                header.WriteSingle(vec.X);
                header.WriteSingle(vec.Y);
                header.WriteSingle(vec.Z);
            }
            header.Skip(4);
            var bytes = frames.FramePayload is SmallXAnimTransFramePayload small
                ? Encode(small.Frames, 3, static (writer, point) =>
                    {
                        writer.WriteByte(point.X);
                        writer.WriteByte(point.Y);
                        writer.WriteByte(point.Z);
                    })
                : Encode(((LargeXAnimTransFramePayload)frames.FramePayload).Frames, 6,
                    static (writer, point) => { Short(writer, point.X); Short(writer, point.Y); Short(writer, point.Z); });
            return Sequence(field, frames.DynamicFrames, frames.FramesPointer.Untyped, bytes,
                translation.SmallTrans == 0 ? 4 : 1, header.Complete());
        }

        LinkStorageSymbol Sequence(string channel, XAnimDynamicFrames keys, XPointerReference pointer,
            byte[] bytes, int alignment = 4, byte[]? header = null)
        {
            var path = channel + ".Frames.";
            var indices = LinkStorageSymbol.SourceBytes(Large, Keys(keys.FrameIndices), width);
            var payload = Save(pointer, bytes, alignment, path + "Payload");
            return LinkStorageSymbol.SourceBytes(Large, header ?? new byte[4], 4, owner => [
                new MaterializeStorageLinkOperation(indices, path + "DynamicFrames"),
                DirectOperation(owner, header == null ? 0 : 24, payload, path + "Payload")
            ]);
        }
    }
}
