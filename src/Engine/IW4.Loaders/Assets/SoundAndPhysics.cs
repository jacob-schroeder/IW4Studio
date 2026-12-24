using IW4.Game.Assets.Physics;
using IW4.Game.Assets.Sound;
using IW4.Game.IO;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Runtime.Database;
using IW4.Loaders.Database;

namespace IW4.Loaders.Assets.Sound
{
    // The 0x1C-byte root is staged in TEMP. The seek table loads in LARGE and codec bytes in
    // PHYSICAL at 64-byte alignment.
    public sealed class LoadedSoundLoader() : XAssetLoader<LoadedSound>(XAssetType.LoadedSound, LoadedSound.SerializedSize, "LoadedSound")
    {
        protected override LoadedSound? HandleUnresolvedReference(XPointerReference pointer,
            DbLoadExecutionContext context, bool requireAsset) =>
            requireAsset ? base.HandleUnresolvedReference(pointer, context, true) : null;

        protected override LoadedSound? ResolvePackedPointer(XPointerReference pointer, DbLoadExecutionContext context, bool requireAsset)
        {
            context.PointerReader.ValidateOffsetPointerRange<LoadedSound>(pointer, SerializedSize, AssetName);
            var sound = context.ResolveCanonicalAsset<LoadedSound>(pointer, AssetType);
            if (sound != null)
                context.PatchCanonicalAssetPointerCellIfPresent(pointer, sound, "Canonical LoadedSound has no runtime address.");
            return sound ?? HandleUnresolvedReference(pointer, context, requireAsset);
        }

        protected override LoadedSound ReadBody(FastFileCursor cursor, XBlockAddress expectedRootAddress, DbLoadExecutionContext context)
        {
            int start = cursor.Offset;
            var root = OpenRoot(cursor, expectedRootAddress, context);
            var key = root.Direct<string>(context);
            int size = root.ReadInt32();
            if (size > SoundFile.MaxInMemoryPayloadBytes)
                throw new InvalidDataException($"LoadedSound physical data size {size:N0} bytes exceeds the {SoundFile.MaxInMemoryPayloadBytes / 1048576} MiB in-memory sound limit.");
            ushort duration = root.ReadUInt16(), channels = root.ReadUInt16(), rate = root.ReadUInt16();
            ushort skip = root.ReadUInt16(), trim = root.ReadUInt16(), count = root.ReadUInt16();
            var seek = root.Direct<byte[]>(context);
            var samples = root.Direct<byte[]>(context);
            CheckRoot(root);

            using var data = new AssetBlock(context);
            var name = context.PointerReader.LoadXString(cursor, key);
            var index = Bytes(context, cursor, seek.Untyped, checked(4 * count), 4, "LoadedSound.seekTable");
            using var physical = new AssetBlock(context, XFileBlockType.PHYSICAL);
            var payload = Bytes(context, cursor, samples.Untyped, size, 64, "LoadedSound.physicalData");
            return new()
            {
                RuntimeAddress = expectedRootAddress, Offset = start, NamePointer = key, Name = name,
                DurationMilliseconds = duration, ChannelCount = channels, SampleRate = rate,
                InitialSkipSamples = skip, EndTrimSamples = trim, SeekTableCount = count,
                SeekTablePointer = seek, SeekTableMemory = index, PhysicalDataByteCount = size,
                PhysicalDataPointer = samples, PhysicalDataMemory = payload
            };
        }

        static ReadOnlyMemory<byte>? Bytes(DbLoadExecutionContext db, FastFileCursor input, XPointerReference pointer,
            int size, int alignment, string label)
        {
            if (size < 0) throw new InvalidDataException($"{label} has invalid negative byte count {size}.");
            switch (pointer.Type)
            {
                case PointerType.Offset when pointer.PackedAddress == db.Blocks.CurrentAddress:
                    return db.Blocks.LoadPayload(input, size);
                case PointerType.Offset when size > 0:
                    db.PointerReader.ValidateOffsetPointerRange<byte[]>(pointer, size, label);
                    return null;
                case PointerType.Offset or PointerType.Null:
                    return null;
                case PointerType.Inline or PointerType.Insert:
                    return AssetData.InlineBytes(db, input, pointer, size, alignment, out _, retain: true);
                default:
                    throw AssetData.Unsupported(pointer, label);
            }
        }
    }

    public sealed class SndCurveLoader() : XAssetLoader<SndCurve>(XAssetType.SndCurve, SndCurve.SerializedSize, "SndCurve")
    {
        protected override SndCurve? HandleUnresolvedReference(XPointerReference pointer,
            DbLoadExecutionContext context, bool requireAsset) =>
            requireAsset ? base.HandleUnresolvedReference(pointer, context, true) : null;

        protected override SndCurve RegisterAsset(SndCurve asset, ProviderRegistrationOccurrence providerRegistration,
            DbLoadExecutionContext context) => context.DB_AddXAsset(asset, providerRegistration);

        protected override SndCurve ReadBody(FastFileCursor cursor, XBlockAddress expectedRootAddress, DbLoadExecutionContext context)
        {
            int start = cursor.Offset;
            var root = OpenRoot(cursor, expectedRootAddress, context);
            var key = root.Direct<string>(context);
            ushort count = root.ReadUInt16(), pad = root.ReadUInt16();
            var points = new SndCurveKnot[SndCurve.MaxKnotCount];
            for (int index = 0; index < points.Length; ++index)
                points[index] = new(root.ReadSingle(), root.ReadSingle());
            CheckRoot(root);
            using var data = new AssetBlock(context);
            return new()
            {
                RuntimeAddress = expectedRootAddress, Offset = start, FilenamePointer = key,
                Filename = context.PointerReader.LoadXString(cursor, key),
                Knots = points, KnotCount = count, Padding = pad
            };
        }
    }
}

namespace IW4.Loaders.Assets.Physics
{
    public sealed class PhysPresetLoader() : XAssetLoader<PhysPresetAsset>(XAssetType.PhysPreset, PhysPresetAsset.SerializedSize, "PhysPreset")
    {
        protected override PhysPresetAsset? HandleUnresolvedReference(XPointerReference pointer,
            DbLoadExecutionContext context, bool requireAsset) =>
            requireAsset ? base.HandleUnresolvedReference(pointer, context, true) : null;

        protected override PhysPresetAsset RegisterAsset(PhysPresetAsset asset, ProviderRegistrationOccurrence providerRegistration,
            DbLoadExecutionContext context) => context.DB_AddXAsset(asset, providerRegistration);

        protected override PhysPresetAsset ReadBody(FastFileCursor cursor, XBlockAddress expectedRootAddress, DbLoadExecutionContext context)
        {
            int start = cursor.Offset;
            var root = OpenRoot(cursor, expectedRootAddress, context);
            var key = root.Direct<string>(context);
            int sound = root.ReadInt32();
            float mass = root.ReadSingle(), bounce = root.ReadSingle(), friction = root.ReadSingle();
            float bullet = root.ReadSingle(), blast = root.ReadSingle();
            var prefix = root.Direct<string>(context);
            float spread = root.ReadSingle(), speed = root.ReadSingle();
            byte cylinder = root.ReadByte(), surface = root.ReadByte();
            ushort pad = root.ReadUInt16();
            CheckRoot(root);
            using var data = new AssetBlock(context);
            return new()
            {
                RuntimeAddress = expectedRootAddress, Offset = start, NamePointer = key,
                Name = context.PointerReader.LoadXString(cursor, key),
                SoundClassIndex = sound, Mass = mass, Bounce = bounce, Friction = friction,
                BulletForceScale = bullet, ExplosiveForceScale = blast, SndAliasPrefixPointer = prefix,
                SndAliasPrefix = context.PointerReader.LoadXString(cursor, prefix),
                PiecesSpreadFraction = spread, PiecesUpwardVelocity = speed,
                TempDefaultToCylinder = cylinder, PerSurfaceSndAlias = surface, Pad2A = pad
            };
        }
    }
}
