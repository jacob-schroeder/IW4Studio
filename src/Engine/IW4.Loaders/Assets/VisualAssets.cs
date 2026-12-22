using IW4.Game.IO;
using IW4.Game.Zone;
using IW4.Game.Pointers;
using IW4.Game.Assets.Font;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.LightDef;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Tracer;
using IW4.Game.Database.Streaming;
using IW4.Loaders.Assets.Image;
using IW4.Loaders.Assets.Material;
using IW4.Loaders.Database;
using IW4.Runtime.Database;

namespace IW4.Loaders.Assets.Image
{
    public sealed class GfxImageLoader() : XAssetLoader<GfxImageAsset>(XAssetType.Image, GfxImageAsset.SerializedSize, "GfxImage")
    {
        protected override GfxImageAsset? ResolvePackedPointer(XPointerReference pointer, DbLoadExecutionContext context, bool requireAsset)
        {
            if (ResolveAndPatchAliasCell(pointer, context) == null)
                context.PointerReader.ValidateOffsetPointerRange<GfxImageAsset>(pointer, SerializedSize, AssetName);
            return context.ResolveGfxImage(pointer);
        }

        protected override GfxImageAsset RegisterAsset(GfxImageAsset asset, ProviderRegistrationOccurrence providerRegistration,
            DbLoadExecutionContext context) => context.DB_AddXAsset(asset, providerRegistration);

        protected override GfxImageAsset ReadBody(FastFileCursor cursor, XBlockAddress rootAddress, DbLoadExecutionContext context)
        {
            int start = cursor.Offset;
            var root = OpenRoot(cursor, rootAddress, context);
            byte format = root.ReadByte(), levels = root.ReadByte(), dimensions = root.ReadByte(), faces = root.ReadByte();
            uint control = root.ReadUInt32();
            ushort w = root.ReadUInt16(), h = root.ReadUInt16(), d = root.ReadUInt16();
            byte memory = root.ReadByte(), lod = root.ReadByte();
            uint pitch = root.ReadUInt32(), offset = root.ReadUInt32();
            var map = (MapType)root.ReadByte();
            var semantic = (TextureSemantic)root.ReadByte();
            byte category = root.ReadByte(), srgb = root.ReadByte();
            uint card = root.ReadUInt32();
            ushort bw = root.ReadUInt16(), bh = root.ReadUInt16(), bd = root.ReadUInt16();
            byte baseLevels = root.ReadByte(), cache = root.ReadByte();
            var pixels = context.PointerReader.ReadCell(root, XPointerResolutionMode.Direct);

            var parts = new GfxImageStreamData[GfxImageStreamData.EntryCount];
            for (int n = 0; n < parts.Length; ++n)
                parts[n] = new(root.ReadUInt16(), root.ReadUInt16(), root.ReadUInt32());
            var sizes = GfxImageStreamData.ValidateProfileAndComputePartByteCounts(parts);
            var index = context.AllocateGfxImageStreamIndex(sizes.Any(size => size != 0));
            var streams = context.GetGfxImageStreamEntries(index);
            var key = root.Direct<string>(context);
            CheckRoot(root);

            using var data = new AssetBlock(context);
            var name = context.PointerReader.LoadXString(cursor, key);
            byte[] bytes = [];
            // The pixel word signals presence even when it resembles a packed offset.
            if (pixels.Raw != 0)
            {
                int size = GfxImagePixelLayout.ComputePayloadByteCount(new GfxImageFormat(format), levels,
                    faces != 0, new GfxImageTextureRemap(control), w, h, d);
                var cell = pixels.CellAddress ?? throw new InvalidDataException(
                    $"GfxImage payload pointer 0x{pixels.Raw:X8} has no destination cell address.");
                using var storage = new AssetBlock(context,
                    semantic == TextureSemantic.WaterMap ? XFileBlockType.RUNTIME : XFileBlockType.PHYSICAL);
                var blocks = context.Blocks;
                blocks.AlignCurrent(128);
                blocks.WriteInt32(cell, XPointerCodec.Encode(blocks.CurrentAddress));
                bytes = blocks.Load(cursor, size);
            }
            return new()
            {
                RuntimeAddress = rootAddress, Offset = start, NamePointer = key, Name = name,
                Format = format, LevelCount = levels, DimensionCount = (GfxImageDimension)dimensions,
                MultiFaceControl = faces, TextureControl1 = control, Width = w, Height = h, Depth = d,
                MemoryLocation = (GfxImageMemoryLocation)memory, MinLodControl = lod,
                RenderTargetPitch = pitch, PixelsOffset = offset, MapType = map, TextureSemantic = semantic,
                Category = (ImageCategory)category, UseSrgbReads = srgb, CardMemory = card,
                BaseWidth = bw, BaseHeight = bh, BaseDepth = bd, BaseLevelCount = baseLevels,
                Cached = (GfxImageCached)cache, PayloadPointer = pixels, PayloadBytes = bytes,
                PayloadByteCount = bytes.Length, StreamData = parts, StreamImageIndex = index, StreamEntries = streams
            };
        }
    }
}

namespace IW4.Loaders.Assets.LightDef
{
    public sealed class LightDefLoader() : XAssetLoader<LightDefAsset>(XAssetType.LightDef, LightDefAsset.SerializedSize, "LightDef")
    {
        readonly GfxImageLoader images = new();
        protected override bool ValidatePackedPointerRange => false;

        protected override LightDefAsset ReadBody(FastFileCursor cursor, XBlockAddress expectedRootAddress, DbLoadExecutionContext context)
        {
            int start = cursor.Offset;
            var root = OpenRoot(cursor, expectedRootAddress, context);
            var key = root.Direct<string>(context);
            var texture = context.PointerReader.ReadPointer<GfxImageAsset>(root, XPointerResolutionMode.AliasCell);
            var sampler = (MaterialSamplerState)root.ReadByte();
            var pad = root.ReadBytes(3);
            uint first = root.ReadUInt32();
            CheckRoot(root);
            using var data = new AssetBlock(context);
            return new()
            {
                RuntimeAddress = expectedRootAddress, Offset = start, NamePointer = key,
                Name = context.PointerReader.LoadXString(cursor, key),
                ImagePointer = texture, Image = images.LoadFromPointer(cursor, texture.Untyped, context),
                SamplerState = sampler, Pad09To0B = pad, LmapLookupStart = first
            };
        }
    }
}

namespace IW4.Loaders.Assets.Font
{
    public sealed class FontLoader() : XAssetLoader<FontAsset>(XAssetType.Font, FontAsset.SerializedSize, "Font")
    {
        readonly MaterialLoader materials = new();
        protected override bool ValidatePackedPointerRange => false;

        protected override FontAsset ReadBody(FastFileCursor cursor, XBlockAddress expectedRootAddress, DbLoadExecutionContext context)
        {
            int start = cursor.Offset;
            var root = OpenRoot(cursor, expectedRootAddress, context);
            var key = root.Direct<string>(context);
            int height = root.ReadInt32(), count = root.ReadInt32();
            var surface = context.PointerReader.ReadPointer<MaterialAsset>(root, XPointerResolutionMode.AliasCell);
            var glow = context.PointerReader.ReadPointer<MaterialAsset>(root, XPointerResolutionMode.AliasCell);
            var table = root.Direct<FontGlyph[]>(context);
            CheckRoot(root);
            using var data = new AssetBlock(context);
            return new()
            {
                RuntimeAddress = expectedRootAddress, Offset = start, NamePointer = key,
                Name = context.PointerReader.LoadXString(cursor, key), PixelHeight = height,
                MaterialPointer = surface, Material = materials.LoadFromPointer(cursor, surface.Untyped, context),
                GlowMaterialPointer = glow, GlowMaterial = materials.LoadFromPointer(cursor, glow.Untyped, context),
                GlyphCount = count, GlyphsPointer = table, Glyphs = DecodeGlyphs(cursor, context, table.Untyped, count)
            };
        }

        static FontGlyph[] DecodeGlyphs(FastFileCursor source, DbLoadExecutionContext db, XPointerReference p, int count)
        {
            if (count < 0) throw new InvalidDataException($"Invalid negative Font glyph count {count}.");
            int stride = FontAsset.GlyphSerializedSize;
            int size = checked(stride * count);
            if (p.Type == PointerType.Offset)
                db.PointerReader.ValidateOffsetPointerRange<FontGlyph[]>(p, size, "FontGlyph[]");
            if (p.Type is not (PointerType.Inline or PointerType.Insert)) return [];
            var buffer = AssetData.InlineBytes(db, source, p, size, 4, out var address);
            var row = new FastFileCursor(buffer, address);
            var result = new FontGlyph[count];
            for (int n = 0; n < count; ++n)
            {
                int at = row.Offset;
                result[n] = new(row.ReadUInt16(), unchecked((sbyte)row.ReadByte()), unchecked((sbyte)row.ReadByte()),
                    row.ReadByte(), row.ReadByte(), row.ReadByte(), row.ReadByte(),
                    row.ReadSingle(), row.ReadSingle(), row.ReadSingle(), row.ReadSingle());
                AssetData.Check("FontGlyph", row.Offset - at, stride);
            }
            return result;
        }
    }
}

namespace IW4.Loaders.Assets.Tracer
{
    public sealed class TracerDefLoader() : XAssetLoader<TracerDefAsset>(XAssetType.Tracer, TracerDefAsset.SerializedSize, "TracerDef")
    {
        readonly MaterialLoader materials = new();

        protected override TracerDefAsset RegisterAsset(TracerDefAsset asset, ProviderRegistrationOccurrence providerRegistration,
            DbLoadExecutionContext context) => context.DB_AddXAsset(asset, providerRegistration);

        protected override TracerDefAsset ReadBody(FastFileCursor cursor, XBlockAddress expectedRootAddress, DbLoadExecutionContext context)
        {
            int start = cursor.Offset;
            var root = OpenRoot(cursor, expectedRootAddress, context);
            var key = root.Direct<string>(context);
            var surface = context.PointerReader.ReadPointer<MaterialAsset>(root,
                XPointerResolutionMode.AliasCell, XPointerNullability.Nullable);
            uint interval = root.ReadUInt32();
            float speed = root.ReadSingle(), length = root.ReadSingle(), width = root.ReadSingle();
            float radius = root.ReadSingle(), step = root.ReadSingle();
            var palette = new TracerColor[TracerDefAsset.ColorCount];
            for (int n = 0; n < palette.Length; ++n)
                palette[n] = new(root.ReadSingle(), root.ReadSingle(), root.ReadSingle(), root.ReadSingle());
            CheckRoot(root);
            using var data = new AssetBlock(context);
            return new()
            {
                RuntimeAddress = expectedRootAddress, Offset = start, NamePointer = key,
                Name = context.PointerReader.LoadXString(cursor, key),
                MaterialPointer = surface, Material = materials.LoadFromPointer(cursor, surface.Untyped, context),
                DrawInterval = interval, Speed = speed, BeamLength = length, BeamWidth = width,
                ScrewRadius = radius, ScrewDistance = step, Colors = palette
            };
        }
    }
}
