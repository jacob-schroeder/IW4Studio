using IW4.Game.Assets;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Math;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Linker.Contracts;

namespace IW4.Linker.Plans;

// Rebuilds authored storage in native load order. Post-load visibility,
// texture and GPU state is reserved without copying mutable runtime bytes.
internal sealed class GfxWorldLinkPlan : AssetLinkPlan
{
    internal override LinkStorageSymbol Root { get; }

    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        GfxWorldAsset definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(freeze);
        bool matches = definition.Name == originalSerializedName;
        if (originalSerializedName.StartsWith(','))
        {
            if (!matches || !Empty(definition))
                throw new InvalidDataException("A comma-prefixed GfxWorld provider must have a zeroed reference body.");
            return ExternalAssetLinkPlan.Create(key, XAssetType.GfxMap, originalSerializedName, freeze);
        }
        if (!matches)
            throw new InvalidDataException("GfxWorld.Name must equal the provider's exact serialized name.");
        return new GfxWorldLinkPlan(key, originalSerializedName, freeze, definition);
    }

    private const string World = "GfxWorld.", Draw = World + "WorldDraw.",
        Grid = World + "LightGrid.", Static = World + "Dpvs.", Dynamic = World + "DpvsDyn.";

    private GfxWorldLinkPlan(AssetKey key, string name, LinkAssetFreezeScope scope, GfxWorldAsset world)
        : base(key, name, scope.FreezeProviderName(name, 0, "Asset.Name"))
    {
        Validate(world);
        var data = new Block(scope, GfxWorldAsset.SerializedSize);
        data.Text("Asset.Name", NameStorage);
        data.Text(World + "BaseName", world.BaseName is null ? null :
            scope.FreezeRequiredXString(world.BaseName, world.BaseNamePointer.Untyped, World + "BaseName"));
        data.Geometry(world);
        data.Drawing(world.WorldDraw);
        data.Lighting(world.LightGrid);
        data.Environment(world);
        data.Shadows(world);
        data.Visibility(world.Dpvs);
        data.Entities(world.DpvsDyn, world.DpvsPlanes.CellCount);
        data.Tail(world);
        Root = data.Build();
    }

    // Record pointer cells while writing, then bind them relative to the final storage view.
    private sealed class Block(LinkAssetFreezeScope scope, int size)
    {
        private readonly LinkTemplateWriter bytes = new(size);
        private readonly List<(int Position, Func<LinkStorageCell, LinkOperation> Bind)> links = [];
        private int cursor;

        public LinkStorageSymbol Build() =>
            LinkStorageSymbol.SourceBytes(XFileBlockType.TEMP, bytes.Complete(), 4, root => Bind(root, 0));

        private IEnumerable<LinkOperation> Bind(LinkStorageSymbol storage, int addend)
        {
            foreach (var (position, bind) in links)
                yield return bind(new LinkStorageCell(storage, checked(addend + position)));
        }

        private void Gap(int length)
        {
            bytes.Skip(length);
            cursor += length;
        }

        private void Byte(byte value) { bytes.WriteByte(value); cursor++; }
        private void Raw(IReadOnlyList<byte> list)
        {
            bytes.WriteBytes(list.ToArray());
            cursor += list.Count;
        }

        private void Shorts(params ReadOnlySpan<ushort> numbers)
        {
            foreach (ushort value in numbers) bytes.WriteUInt16(value);
            cursor += numbers.Length * 2;
        }

        private void Signed(params ReadOnlySpan<int> numbers)
        {
            foreach (int value in numbers) bytes.WriteInt32(value);
            cursor += numbers.Length * 4;
        }

        private void Words(params ReadOnlySpan<uint> numbers)
        {
            foreach (uint value in numbers) bytes.WriteUInt32(value);
            cursor += numbers.Length * 4;
        }

        private void Floats(params ReadOnlySpan<float> numbers)
        {
            foreach (float value in numbers) bytes.WriteSingle(value);
            cursor += numbers.Length * 4;
        }

        private void Vector(string path, IReadOnlyList<float> list, int length = 3)
        {
            Optional(path, list.Count, length);
            if (list.Count == 0) Gap(length * 4);
            else
            {
                foreach (float value in list) bytes.WriteSingle(value);
                cursor += length * 4;
            }
        }

        private void Counts(string path, IReadOnlyList<uint> list, int length = 2)
        {
            Optional(path, list.Count, length);
            if (list.Count == 0) Gap(length * 4);
            else
            {
                foreach (uint value in list) bytes.WriteUInt32(value);
                cursor += length * 4;
            }
        }

        private void Box(Bounds value)
        {
            ArgumentNullException.ThrowIfNull(value);
            var mid = value.MidPoint;
            var half = value.HalfSize;
            Floats(mid.X, mid.Y, mid.Z, half.X, half.Y, half.Z);
        }

        public void Text(string path, LinkStorageSymbol? text)
        {
            if (text != null)
                links.Add((cursor, cell => new XStringLinkOperation(cell, LinkStorageView.Whole(text), true, path)));
            Gap(4);
        }

        private void Asset(string path, XPointerReference pointer, BaseAsset? asset, XAssetType type)
        {
            Provider(FreezeProviderDependency(pointer, asset, type, path));
        }

        private void Provider(AssetDependency? reference)
        {
            if (reference is { } dependency)
                links.Add((cursor, cell => new ProviderLinkOperation(cell, dependency)));
            Gap(4);
        }

        private void Reserve(string path, int length, int alignment = 4, bool arena = false, int? position = null)
        {
            if (length != 0)
            {
                var storage = LinkStorageSymbol.SourceFree(arena ? XFileBlockType.VIRTUAL : XFileBlockType.RUNTIME,
                    length, alignment, arena ? LinkMaterializationKind.VirtualReservation : LinkMaterializationKind.RuntimeZeroFill);
                links.Add((position ?? cursor, cell =>
                    new PresenceStorageLinkOperation(cell, LinkStorageView.Whole(storage), path)));
            }
            if (position == null) Gap(4);
        }

        private readonly record struct Field(string Path, LinkStorageTarget? Target, bool Layer = false);

        private void Point(Field field)
        {
            if (field.Target.HasValue)
                links.Add((cursor, cell =>
                {
                    var target = field.Target.Value;
                    var link = new DirectStorageLinkOperation(cell, target.View, target.CanMaterializeRoot, field.Path);
                    return field.Layer ? link with { RequiredAddressAlignment = 4 } : link;
                }));
            Gap(4);
        }

        private static bool Absent(string path, XPointerReference pointer, int count)
        {
            if (count != 0) return false;
            if (pointer.Type != PointerType.Null)
                throw new NotSupportedException($"{path} cannot preserve present-empty direct storage.");
            return true;
        }

        private Field Blob(string path, XPointerReference pointer, IReadOnlyList<byte> values,
            int alignment = 1, bool layer = false)
        {
            ArgumentNullException.ThrowIfNull(values);
            if (Absent(path, pointer, values.Count)) return default;
            var block = layer ? XFileBlockType.PHYSICAL : XFileBlockType.LARGE;
            return new(path, scope.FreezeStorage(pointer, values.ToArray(), block, alignment, null, path), layer);
        }

        private Field Indices(string path, XPointerReference pointer,
            IReadOnlyList<ushort> values, bool view = false)
        {
            ArgumentNullException.ThrowIfNull(values);
            if (Absent(path, pointer, values.Count)) return default;
            var buffer = new LinkTemplateWriter(checked(2 * values.Count));
            foreach (ushort index in values) buffer.WriteUInt16(index);
            var payload = buffer.Complete();
            var target = view
                ? scope.FreezeStorageView(pointer, payload, XFileBlockType.LARGE, 2, null, path, allowStandaloneDetach: true)
                : scope.FreezeStorage(pointer, payload, XFileBlockType.LARGE, 2, null, path);
            return new(path, target);
        }

        private Field Table<T>(string path, XPointerReference pointer, IReadOnlyList<T> values,
            int stride, Action<Block, T, string> emit, bool linked = false, int alignment = 4)
        {
            ArgumentNullException.ThrowIfNull(values);
            if (Absent(path, pointer, values.Count)) return default;
            var rows = new Block(scope, checked(stride * values.Count));
            for (int i = 0; i < values.Count; ++i)
            {
                var row = values[i];
                string label = $"{path}[{i}]";
                if (row is null) throw new InvalidDataException($"{label} cannot be null.");
                emit(rows, row, label);
            }
            return new(path, scope.FreezeStorage(pointer, rows.bytes.Complete(), XFileBlockType.LARGE,
                alignment, linked ? rows.Bind : null, path));
        }

        public void Geometry(GfxWorldAsset world)
        {
            Signed(world.PlaneCount, world.NodeCount, world.SurfaceCount);
            Words(world.SkyCount);
            Point(Table(World + "Skies", world.SkiesPointer.Untyped, world.Skies, GfxSky.SerializedSize, (block, sky, path) =>
            {
                block.Signed(sky.SkySurfCount);
                block.Point(block.Table(path + ".SkyStartSurfs", sky.SkyStartSurfsPointer.Untyped, sky.SkyStartSurfs, 4,
                    (row, startSurface, _) => row.Signed(startSurface)));
                block.Asset(path + ".SkyImage", sky.SkyImagePointer.Untyped, sky.SkyImage, XAssetType.Image);
                block.Signed(sky.SkySamplerState);
            }, true));
            Signed(world.SunPrimaryLightIndex, world.PrimaryLightCount, world.SortKeyLitDecal, world.SortKeyEffectDecal,
                world.SortKeyEffectAuto, world.SortKeyDistortion);
            var planes = world.DpvsPlanes;
            Signed(planes.CellCount);
            Point(Table(World + "DpvsPlanes.Planes", planes.PlanesPointer.Untyped, planes.Planes,
                DpvsPlane.SerializedSize, (block, plane, _) =>
                {
                    block.Floats(plane.NormalX, plane.NormalY, plane.NormalZ, plane.Distance);
                    block.Byte(plane.Type);
                    block.Byte(plane.SignBits);
                    block.Shorts(plane.Pad12);
                }));
            Point(Indices(World + "DpvsPlanes.Nodes", planes.NodesPointer.Untyped, planes.Nodes));
            Reserve(World + "DpvsPlanes.SceneEntCellBits", checked(2048 * planes.CellCount));
            Point(Table(World + "CellTreeCounts", world.CellTreeCountsPointer.Untyped, world.CellTreeCounts,
                GfxCellTreeCount.SerializedSize, (block, count, _) => block.Words(count.AabbTreeCount)));
            Point(Table(World + "CellTrees", world.CellTreesPointer.Untyped, world.CellTrees, GfxCellTree.SerializedSize,
                (block, tree, path) => block.Trees(tree, path + ".AabbTrees"), true, 128));
            Point(Table(World + "Cells", world.CellsPointer.Untyped, world.Cells, GfxCell.SerializedSize, (block, cell, path) =>
            {
                var portals = block.Table(path + ".Portals", cell.PortalsPointer.Untyped, cell.Portals, GfxPortal.SerializedSize,
                    (portalBlock, portal, portalPath) =>
                    {
                        var vertices = portalBlock.Table(portalPath + ".Vertices", portal.VerticesPointer.Untyped, portal.Vertices,
                            GfxPortalVertex.SerializedSize, (vertexBlock, vertex, _) => vertexBlock.Floats(vertex.X, vertex.Y, vertex.Z));
                        portalBlock.Gap(12);
                        var plane = portal.Plane;
                        portalBlock.Floats(plane.NormalX, plane.NormalY, plane.NormalZ, plane.Distance);
                        portalBlock.Point(vertices);
                        portalBlock.Shorts(portal.CellIndex);
                        portalBlock.Byte(portal.VertexCount);
                        portalBlock.Byte(portal.Pad23);
                        portalBlock.Vector(portalPath + ".HullAxis", portal.HullAxis, 6);
                    }, true);
                var probes = block.Blob(path + ".ReflectionProbes", cell.ReflectionProbesPointer.Untyped, cell.ReflectionProbes);
                block.Box(cell.Bounds);
                block.Signed(cell.PortalCount);
                block.Point(portals);
                block.Byte(cell.ReflectionProbeCount);
                block.Raw(cell.Pad21);
                block.Point(probes);
            }, true));
        }

        private void Trees(GfxCellTree cell, string path)
        {
            LinkStorageTarget? root = null;
            ArraySegment<ushort> source = default;
            bool first = true;
            Point(Table(path, cell.AabbTreesPointer.Untyped, cell.AabbTrees, GfxAabbTree.SerializedSize, (block, row, rowPath) =>
            {
                Field target;
                var field = rowPath + ".SModelIndexes";
                var indices = row.SModelIndexes;
                if (root is { } owner && row.SModelIndexesPointer.Raw == 0 &&
                    indices is ArraySegment<ushort> part && part.Count > 0 && ReferenceEquals(part.Array, source.Array))
                {
                    // Sorting through the root must also reorder each child slice.
                    int start = checked(2 * (part.Offset - source.Offset)), bytes = checked(2 * part.Count);
                    var view = owner.View;
                    if (start < 0 || bytes > view.Length - start)
                        throw new InvalidDataException($"{field} are outside the cell root's model list.");
                    target = new(field, new LinkStorageTarget(new LinkStorageView(view.Storage,
                        checked(view.Addend + start), bytes), false));
                }
                else
                {
                    target = block.Indices(field, row.SModelIndexesPointer.Untyped, indices, true);
                    if (first && indices is ArraySegment<ushort> whole)
                        (root, source) = (target.Target, whole);
                }
                first = false;
                block.Box(row.Bounds);
                block.Shorts(row.ChildCount, row.SurfaceCount, row.StartSurfIndex, row.SModelIndexCount);
                block.Point(target);
                block.Signed(row.ChildrenOffset);
            }, true));
        }

        public void Drawing(GfxWorldDraw draw)
        {
            Words(draw.ReflectionProbeCount);
            var images = draw.ReflectionProbeImages;
            var field = Draw + "ReflectionProbeImages";
            var pointer = draw.ReflectionProbeImagesPointer.Untyped;
            var pointers = draw.ReflectionProbeImagePointers;
            if (pointers.Count != 0 && pointers.Count != images.Count)
                throw new InvalidDataException($"{field} pointer and semantic rows must agree.");
            if (Absent(field, pointer, images.Count)) Gap(4);
            else
            {
                var refs = new Block(scope, checked(images.Count * 4));
                for (int i = 0; i < images.Count; i++)
                    refs.Asset($"{field}[{i}]", pointers.Count == 0 ? default : pointers[i].Untyped,
                        images[i], XAssetType.Image);
                Point(new(field, scope.FreezeStorage(pointer, refs.bytes.Complete(), XFileBlockType.LARGE, 4,
                    refs.Bind, field)));
            }
            Point(Table(Draw + "ReflectionProbeOrigins", draw.ReflectionProbeOriginsPointer.Untyped,
                draw.ReflectionProbeOrigins, GfxReflectionProbe.SerializedSize, (block, probe, _) =>
                    block.Floats(probe.OffsetX, probe.OffsetY, probe.OffsetZ)));
            Reserve(Draw + "ReflectionProbeTextures", checked((int)draw.ReflectionProbeCount * GfxTexture.SerializedSize));
            Signed(draw.LightmapCount);
            Point(Table(Draw + "Lightmaps", draw.LightmapsPointer.Untyped, draw.Lightmaps, GfxLightmapArray.SerializedSize,
                (block, map, path) =>
                {
                    block.Asset(path + ".Primary", map.PrimaryPointer.Untyped, map.Primary, XAssetType.Image);
                    block.Asset(path + ".Secondary", map.SecondaryPointer.Untyped, map.Secondary, XAssetType.Image);
                }, true));
            int textureSize = checked(draw.LightmapCount * GfxTexture.SerializedSize);
            Reserve(Draw + "LightmapPrimaryTextures", textureSize);
            Reserve(Draw + "LightmapSecondaryTextures", textureSize);
            Asset(Draw + "LightmapOverridePrimary", draw.LightmapOverridePrimaryPointer.Untyped,
                draw.LightmapOverridePrimary, XAssetType.Image);
            Asset(Draw + "LightmapOverrideSecondary", draw.LightmapOverrideSecondaryPointer.Untyped,
                draw.LightmapOverrideSecondary, XAssetType.Image);
            Words(draw.VertexCount);
            Point(Blob(Draw + "VertexData.PackedVertices", draw.VertexData.VerticesPointer.Untyped, draw.VertexData.PackedVertices, 16));
            Gap(8);
            Words(draw.VertexLayerDataSize);
            Point(Blob(Draw + "VertexLayerData.PackedLayerData", draw.VertexLayerData.DataPointer.Untyped,
                draw.VertexLayerData.PackedLayerData, layer: true));
            Gap(8);
            Signed(draw.IndexCount);
            Point(Indices(Draw + "Indices", draw.IndicesPointer.Untyped, draw.Indices));
            Gap(4);
        }

        public void Lighting(GfxLightGrid grid)
        {
            Words(grid.HasLightRegionsRaw, grid.SunPrimaryLightIndex);
            foreach (var minimum in grid.Mins) Shorts(minimum);
            foreach (var maximum in grid.Maxs) Shorts(maximum);
            Words((uint)grid.RowAxis, (uint)grid.ColAxis);
            Point(Indices(Grid + "RowDataStart", grid.RowDataStartPointer.Untyped, grid.RowDataStart));
            Words(grid.RawRowDataSize);
            Point(Blob(Grid + "RawRowData", grid.RawRowDataPointer.Untyped, grid.RawRowData));
            Words(grid.EntryCount);
            Point(Table(Grid + "Entries", grid.EntriesPointer.Untyped, grid.Entries, GfxLightGridEntry.SerializedSize,
                (block, entry, _) =>
                {
                    block.Shorts(entry.ColorsIndex);
                    block.Byte(entry.PrimaryLightIndex);
                    block.Byte(entry.NeedsTrace);
                }));
            Words(grid.ColorCount);
            Point(Table(Grid + "Colors", grid.ColorsPointer.Untyped, grid.Colors, GfxLightGridColors.SerializedSize,
                (block, color, path) =>
                {
                    Exact(path + ".RgbBytes", color.RgbBytes.Count, GfxLightGridColors.SerializedSize);
                    block.Raw(color.RgbBytes);
                }));
        }

        public void Environment(GfxWorldAsset world)
        {
            Signed(world.ModelCount);
            Point(Table(World + "Models", world.ModelsPointer.Untyped, world.Models, GfxBrushModel.SerializedSize, (block, model, path) =>
            {
                block.Vector(path + ".WritableMins", model.WritableMins);
                block.Vector(path + ".WritableMaxs", model.WritableMaxs);
                block.Vector(path + ".BoundsMins", model.BoundsMins);
                block.Vector(path + ".BoundsMaxs", model.BoundsMaxs);
                block.Floats(model.Radius);
                block.Shorts(model.SurfaceCount, model.StartSurfIndex);
            }));
            Vector(World + "Mins", world.Mins);
            Vector(World + "Maxs", world.Maxs);
            Words(world.Checksum);
            Signed(world.MaterialMemoryCount);
            Point(Table(World + "MaterialMemory", world.MaterialMemoryPointer.Untyped, world.MaterialMemory,
                MaterialMemory.SerializedSize, (block, material, path) =>
                {
                    block.Asset(path + ".Material", material.MaterialPointer.Untyped, material.Material, XAssetType.Material);
                    block.Signed(material.Memory);
                }, true));
            var sun = world.Sun;
            Words(sun.HasValidDataRaw);
            Asset(World + "Sun.SpriteMaterial", sun.SpriteMaterialPointer.Untyped, sun.SpriteMaterial, XAssetType.Material);
            Asset(World + "Sun.FlareMaterial", sun.FlareMaterialPointer.Untyped, sun.FlareMaterial, XAssetType.Material);
            Floats(sun.SpriteSize, sun.FlareMinSize, sun.FlareMinDot, sun.FlareMaxSize, sun.FlareMaxDot, sun.FlareMaxAlpha);
            Signed(sun.FlareFadeInTime, sun.FlareFadeOutTime);
            Floats(sun.BlindMinDot, sun.BlindMaxDot, sun.BlindMaxDarken);
            Signed(sun.BlindFadeInTime, sun.BlindFadeOutTime);
            Floats(sun.GlareMinDot, sun.GlareMaxDot, sun.GlareMaxLighten);
            Signed(sun.GlareFadeInTime, sun.GlareFadeOutTime);
            Vector(World + "Sun.SunFxPosition", sun.SunFxPosition);
            Vector(World + "OutdoorLookupMatrix", world.OutdoorLookupMatrix, 16);
            Asset(World + "OutdoorImage", world.OutdoorImagePointer.Untyped, world.OutdoorImage, XAssetType.Image);
        }

        private static int At(IReadOnlyList<uint> counts, int index) =>
            counts.Count > 0 ? checked((int)counts[index]) : 0;

        public void Shadows(GfxWorldAsset world)
        {
            checked
            {
                int cells = world.DpvsPlanes.CellCount;
                int row = ((cells + 31) >> 5) * 4;
                Reserve(World + "CellCasterBits", cells * row);
                Reserve(World + "CellCasterBits2", row);
                var counts = world.DpvsDyn.DynEntClientCount;
                int models = At(counts, 0), brushes = At(counts, 1);
                int lights = System.Math.Max(0, world.PrimaryLightCount - world.SunPrimaryLightIndex - 1);
                Reserve(World + "SceneDynModels", models * GfxSceneDynModel.SerializedSize);
                Reserve(World + "SceneDynBrushes", brushes * GfxSceneDynBrush.SerializedSize);
                Reserve(World + "PrimaryLightEntityShadowVis", lights * 0x8000);
                Reserve(World + "PrimaryLightDynEntShadowVis0", lights * models * 4);
                Reserve(World + "PrimaryLightDynEntShadowVis1", lights * brushes * 4);
                Reserve(World + "PrimaryLightForModelDynEnt", models, 1);
            }

            Point(Table(World + "ShadowGeom", world.ShadowGeomPointer.Untyped, world.ShadowGeom, GfxShadowGeometry.SerializedSize,
                (block, shadow, path) =>
                {
                    block.Shorts(shadow.SurfaceCount, shadow.SModelCount);
                    block.Point(block.Indices(path + ".SortedSurfIndex", shadow.SortedSurfIndexPointer.Untyped, shadow.SortedSurfIndex));
                    block.Point(block.Indices(path + ".SModelIndex", shadow.SModelIndexPointer.Untyped, shadow.SModelIndex));
                }, true));
            Point(Table(World + "LightRegions", world.LightRegionPointer.Untyped, world.LightRegions, GfxLightRegion.SerializedSize,
                (block, region, path) =>
                {
                    block.Signed(region.HullCount);
                    block.Point(block.Table(path + ".Hulls", region.HullsPointer.Untyped, region.Hulls, GfxLightRegionHull.SerializedSize,
                        (hullBlock, hull, hullPath) =>
                        {
                            hullBlock.Vector(hullPath + ".KdopMidPoint", hull.KdopMidPoint, 9);
                            hullBlock.Vector(hullPath + ".KdopHalfSize", hull.KdopHalfSize, 9);
                            hullBlock.Words(hull.AxisCount);
                            hullBlock.Point(hullBlock.Table(hullPath + ".Axes", hull.AxesPointer.Untyped, hull.Axes, GfxLightRegionAxis.SerializedSize,
                                (axisBlock, axis, path) =>
                                {
                                    axisBlock.Vector(path + ".Dir", axis.Dir);
                                    axisBlock.Floats(axis.MidPoint, axis.HalfSize);
                                }));
                        }, true));
                }, true));
        }

        private void SurfaceData(GfxWorldDpvsStatic dpvs)
        {
            int surfaceCount = dpvs.Surfaces.Count;
            if (dpvs.SurfaceBounds.Count != surfaceCount)
                throw new InvalidDataException("GfxWorld.Dpvs authored-surface mapping does not parallel the surface tables.");
            var order = dpvs.GetRuntimeSlotByAuthoredIndex();
            var inverse = new int[surfaceCount];
            var surfaces = new GfxSurface[surfaceCount];
            var bounds = new GfxSurfaceBounds[surfaceCount];
            for (int i = 0; i < surfaceCount; i++)
            {
                int slot = order[i];
                inverse[slot] = i;
                (surfaces[i], bounds[i]) = (dpvs.Surfaces[slot], dpvs.SurfaceBounds[slot]);
            }
            ushort[] indices = new ushort[dpvs.SortedSurfIndex.Count];
            for (int i = 0; i < indices.Length; ++i)
            {
                int slot = dpvs.SortedSurfIndex[i];
                if (slot >= surfaceCount)
                    throw new InvalidDataException($"GfxWorld.Dpvs.SortedSurfIndex[{i}] references invalid runtime slot {slot}.");
                indices[i] = checked((ushort)inverse[slot]);
            }
            Point(Indices(Static + "SortedSurfIndex", dpvs.SortedSurfIndexPointer.Untyped, indices));
            Point(Table(Static + "SModelInsts", dpvs.SModelInstsPointer.Untyped, dpvs.SModelInsts,
                GfxStaticModelInst.SerializedSize, (block, model, _) =>
                {
                    block.Box(model.Bounds);
                    var origin = model.LightingOrigin;
                    block.Floats(origin.X, origin.Y, origin.Z);
                }));
            Point(Table(Static + "Surfaces", dpvs.SurfacesPointer.Untyped, surfaces, GfxSurface.SerializedSize, (block, surface, path) =>
            {
                var material = FreezeProviderDependency(surface.MaterialPointer.Untyped, surface.Material,
                    XAssetType.Material, path + ".Material");
                var triangles = surface.Triangles;
                block.Signed(triangles.VertexLayerData, triangles.BaseVertex);
                block.Words(triangles.MinVertexIndex);
                block.Shorts(triangles.VertexCount, triangles.TriCount);
                block.Signed(triangles.BaseIndex);
                block.Provider(material);
                block.Byte(surface.LightmapIndex);
                block.Byte(surface.ReflectionProbeIndex);
                block.Byte(surface.PrimaryLightIndex);
                block.Byte((byte)surface.Flags);
            }, true));
            Point(Table(Static + "SurfaceBounds", dpvs.SurfaceBoundsPointer.Untyped, bounds, GfxSurfaceBounds.SerializedSize,
                (block, surfaceBounds, path) =>
                {
                    block.Box(surfaceBounds.Bounds);
                    block.Shorts(surfaceBounds.MipRadius);
                    Exact(path + ".InvHighMipRadius", surfaceBounds.InvHighMipRadius.Count, GfxSurfaceBounds.LayerSlotCount);
                    block.Raw(surfaceBounds.InvHighMipRadius);
                    block.Byte(surfaceBounds.TailPadding);
                }));
            Point(Table(Static + "SModelDrawInsts", dpvs.SModelDrawInstsPointer.Untyped, dpvs.SModelDrawInsts,
                GfxStaticModelDrawInst.SerializedSize, (block, instance, path) =>
                {
                    var model = FreezeProviderDependency(instance.ModelPointer.Untyped, instance.Model, XAssetType.XModel, path + ".Model");
                    var place = instance.Placement;
                    block.Vector(path + ".Placement.Origin", place.Origin);
                    block.Counts(path + ".Placement.PackedAxis", place.PackedAxis, 3);
                    block.Floats(place.Scale);
                    block.Provider(model);
                    block.Shorts(instance.CullDist, instance.LightingHandle);
                    block.Byte(instance.ReflectionProbeIndex);
                    block.Byte(instance.PrimaryLightIndex);
                    block.Byte((byte)instance.Flags);
                    block.Byte(instance.FirstMaterialSkinIndex);
                    block.Words(instance.GroundLighting.Packed);
                }, true));
        }

        public void Visibility(GfxWorldDpvsStatic dpvs)
        {
            Words(dpvs.SModelCount, dpvs.StaticSurfaceCount, dpvs.LitSurfsBegin, dpvs.LitSurfsEnd);
            Counts(Static + "VisibilityCounts", dpvs.VisibilityCounts, 8);
            var tables = new Block(scope, 20);
            tables.SurfaceData(dpvs);
            int models = At(dpvs.VisibilityCounts, 6), surfaces = At(dpvs.VisibilityCounts, 7);
            for (int i = 0; i < 3; ++i)
                Reserve($"{Static}SModelVisData[{i}]", checked(models * 4), 128);
            for (int i = 0; i < 3; ++i)
                Reserve($"{Static}SurfaceVisData[{i}]", checked(surfaces * 4), 128);
            foreach (var (offset, bind) in tables.links) links.Add((cursor + offset, bind));
            Raw(tables.bytes.Complete());
            Reserve(Static + "SurfaceMaterials", checked(dpvs.Surfaces.Count * GfxMapDrawSurf.SerializedSize), 8);
            Reserve(Static + "SurfaceCastsSunShadow", checked(surfaces * 4), 128);
            Words(dpvs.UsageCount);
        }

        public void Entities(GfxWorldDpvsDynamic dpvs, int cells)
        {
            var counts = dpvs.DynEntClientWordCount;
            Counts(Dynamic + "DynEntClientWordCount", counts);
            Counts(Dynamic + "DynEntClientCount", dpvs.DynEntClientCount);
            for (int i = 0; i < 2; ++i)
                Reserve($"{Dynamic}DynEntCellBits[{i}]", checked(At(counts, i) * cells * 4));
            // The loader alternates models and brushes, but their cells are grouped by type.
            for (int pass = 0; pass < 3; pass++)
                for (int type = 0; type < 2; type++)
                {
                    int i = type * 3 + pass;
                    Reserve($"{Dynamic}DynEntVisData[{i}]", At(counts, type) << 5, 16, position: cursor + i * 4);
                }
            Gap(24);
        }

        public void Tail(GfxWorldAsset world)
        {
            Words(world.MapVertexChecksum, world.HeroOnlyLightCount);
            Point(Table(World + "HeroOnlyLights", world.HeroOnlyLightsPointer.Untyped, world.HeroOnlyLights,
                GfxHeroOnlyLight.SerializedSize, (block, light, path) =>
                {
                    block.Byte((byte)light.Type);
                    Exact(path + ".Reserved01To03", light.Reserved01To03.Count, 3);
                    block.Raw(light.Reserved01To03);
                    var color = light.Color;
                    var direction = light.Direction;
                    var origin = light.Origin;
                    block.Floats(color.X, color.Y, color.Z, direction.X, direction.Y, direction.Z, origin.X, origin.Y, origin.Z,
                        light.Radius, light.CosHalfFovOuter, light.CosHalfFovInner);
                    block.Signed(light.Exponent);
                }));
            Byte((byte)world.FogTypesAllowed);
            if (world.Pad279To27B.Count > 0) Raw(world.Pad279To27B);
            else Gap(3);
            Signed(world.FragmentProgramUploadCapacity);
            int length = checked(world.FragmentProgramUploadCapacity + 4096);
            Reserve(World + "FragmentProgramUploadArenaA", length, 4096, true);
            Reserve(World + "FragmentProgramUploadArenaB", length, 4096, true);
        }
    }

    private static void Exact(string path, int count, int size)
    {
        if (size != count) throw new InvalidDataException($"{path} requires exactly {size} values.");
    }

    private static void Optional(string path, int count, int size = 3)
    {
        if (count != 0 && size != count)
            throw new InvalidDataException($"{path} must be absent or contain exactly {size} values.");
    }

    private static void Validate(GfxWorldAsset value)
    {
        ArgumentNullException.ThrowIfNull(value.DpvsPlanes);
        ArgumentNullException.ThrowIfNull(value.WorldDraw);
        ArgumentNullException.ThrowIfNull(value.LightGrid);
        ArgumentNullException.ThrowIfNull(value.Sun);
        ArgumentNullException.ThrowIfNull(value.Dpvs);
        ArgumentNullException.ThrowIfNull(value.DpvsDyn);

        static void Match<T>(long count, IReadOnlyList<T> rows, string name, string table)
        {
            if (count < 0 || rows.Count != count)
                throw new InvalidDataException($"GfxWorld.{name} must equal {table}.Count.");
        }

        var planes = value.DpvsPlanes;
        var dpvs = value.Dpvs;
        Match(value.PlaneCount, planes.Planes, "PlaneCount", "DpvsPlanes.Planes");
        Match(value.NodeCount, planes.Nodes, "NodeCount", "DpvsPlanes.Nodes");
        int surfaceCount = value.SurfaceCount;
        if (surfaceCount < 0 || surfaceCount != dpvs.Surfaces.Count || surfaceCount != dpvs.SurfaceBounds.Count)
            throw new InvalidDataException("GfxWorld.SurfaceCount must equal DPVS surface and bound counts.");
        Match(value.SkyCount, value.Skies, "SkyCount", "Skies");
        int cells = planes.CellCount;
        if (cells < 0 || cells != value.CellTreeCounts.Count || cells != value.CellTrees.Count || cells != value.Cells.Count)
            throw new InvalidDataException("GfxWorld cell-tree and cell rows must equal DpvsPlanes.CellCount.");
        Match(value.ModelCount, value.Models, "ModelCount", "Models");
        Match(value.MaterialMemoryCount, value.MaterialMemory, "MaterialMemoryCount", "MaterialMemory");
        Match(value.HeroOnlyLightCount, value.HeroOnlyLights, "HeroOnlyLightCount", "HeroOnlyLights");
        Optional(World + "Mins", value.Mins.Count);
        Optional(World + "Maxs", value.Maxs.Count);
        Optional(World + "OutdoorLookupMatrix", value.OutdoorLookupMatrix.Count, 16);
        Optional(World + "Sun.SunFxPosition", value.Sun.SunFxPosition.Count);
        if (value.Pad279To27B.Count is not (3 or 0))
            throw new InvalidDataException("GfxWorld.Pad279To27B must be absent or exactly three bytes.");
        int sun = value.SunPrimaryLightIndex;
        if (sun < 0 || sun > value.PrimaryLightCount)
            throw new InvalidDataException("GfxWorld primary-light counts are invalid.");
        if (value.FragmentProgramUploadCapacity < 0)
            throw new InvalidDataException("GfxWorld.FragmentProgramUploadCapacity cannot be negative.");

        for (int i = 0; i < cells; i++)
        {
            var trees = value.CellTrees[i].AabbTrees;
            if (value.CellTreeCounts[i].AabbTreeCount != trees.Count)
                throw new InvalidDataException($"GfxWorld.CellTrees[{i}] AABB count disagrees with CellTreeCounts.");
            for (int j = 0; j < trees.Count; ++j)
            {
                var tree = trees[j];
                // PS3 visibility event 0x0D descends into children before reading index lists.
                // Internal rows can aggregate more surfaces and models than one leaf can hold.
                if (tree.ChildCount != 0)
                {
                    int offset = tree.ChildrenOffset;
                    if (offset <= 0 || offset % GfxAabbTree.SerializedSize != 0 ||
                        offset / GfxAabbTree.SerializedSize > trees.Count - j - tree.ChildCount)
                        throw new InvalidDataException($"GfxWorld.CellTrees[{i}].AabbTrees[{j}] has an invalid child range.");
                }
                else if (tree.SModelIndexCount > GfxAabbTree.MaxIndexCount || tree.SurfaceCount > GfxAabbTree.MaxIndexCount)
                    throw new InvalidDataException($"GfxWorld.CellTrees[{i}].AabbTrees[{j}] exceeds the PS3 visibility worker's safe index-list limit ({GfxAabbTree.MaxIndexCount}). Coalesce surfaces or split visibility cells before linking.");
                if (tree.SModelIndexes.Count != tree.SModelIndexCount)
                    throw new InvalidDataException($"GfxWorld.CellTrees[{i}].AabbTrees[{j}].SModelIndexCount disagrees with its index count.");
            }
        }
        for (int i = 0; i < cells; i++)
        {
            var cell = value.Cells[i];
            if (cell.PortalCount != cell.Portals.Count || cell.ReflectionProbeCount != cell.ReflectionProbes.Count || cell.Pad21.Count != 3)
                throw new InvalidDataException($"GfxWorld.Cells[{i}] counts or padding are invalid.");
            for (int j = 0; j < cell.Portals.Count; j++)
            {
                var portal = cell.Portals[j];
                if (portal.VertexCount != portal.Vertices.Count || portal.HullAxis.Count != 6)
                    throw new InvalidDataException($"GfxWorld.Cells[{i}].Portals[{j}] counts are invalid.");
            }
        }

        var draw = value.WorldDraw;
        var probes = draw.ReflectionProbeCount;
        if (probes != draw.ReflectionProbeImages.Count || probes != draw.ReflectionProbeImagePointers.Count ||
            probes != draw.ReflectionProbeOrigins.Count)
            throw new InvalidDataException("GfxWorld.WorldDraw reflection-probe tables must share ReflectionProbeCount.");
        Match(draw.LightmapCount, draw.Lightmaps, "WorldDraw.LightmapCount", "Lightmaps");
        if (16L * draw.VertexCount != draw.VertexData.PackedVertices.Count)
            throw new InvalidDataException("GfxWorld.WorldDraw packed vertex bytes must equal VertexCount * 0x10.");
        if (draw.VertexLayerDataSize != draw.VertexLayerData.PackedLayerData.Count)
            throw new InvalidDataException("GfxWorld.WorldDraw packed layer bytes must equal VertexLayerDataSize.");
        Match(draw.IndexCount, draw.Indices, "WorldDraw.IndexCount", "Indices");

        var grid = value.LightGrid;
        Exact(Grid + "Mins", grid.Mins.Count, 3);
        Exact(Grid + "Maxs", grid.Maxs.Count, 3);
        const GfxLightGridHorizontalAxis xAxis = GfxLightGridHorizontalAxis.X, yAxis = GfxLightGridHorizontalAxis.Y;
        if ((grid.RowAxis, grid.ColAxis) is not ((xAxis, yAxis) or (yAxis, xAxis)))
            throw new InvalidDataException("GfxWorld.LightGrid axes must be the complementary X/Y pair.");
        int axis = (int)grid.RowAxis;
        int width = checked(grid.Maxs[axis] - grid.Mins[axis] + 1);
        if (grid.RowDataStart.Count != width || grid.RawRowDataSize != grid.RawRowData.Count ||
            grid.EntryCount != grid.Entries.Count || grid.ColorCount != grid.Colors.Count)
            throw new InvalidDataException("GfxWorld.LightGrid scalar counts disagree with their tables.");

        int lights = value.PrimaryLightCount;
        if (lights != value.ShadowGeom.Count || lights != value.LightRegions.Count)
            throw new InvalidDataException("GfxWorld shadow and light-region tables must equal PrimaryLightCount.");
        for (int i = 0; i < lights; ++i)
        {
            var shadow = value.ShadowGeom[i];
            if (shadow.SurfaceCount != shadow.SortedSurfIndex.Count || shadow.SModelCount != shadow.SModelIndex.Count)
                throw new InvalidDataException($"GfxWorld.ShadowGeom[{i}] counts disagree with its tables.");
        }
        for (int i = 0; i < lights; ++i)
        {
            var region = value.LightRegions[i];
            if (region.Hulls.Count != region.HullCount)
                throw new InvalidDataException($"GfxWorld.LightRegions[{i}].HullCount disagrees with its table.");
            for (int j = 0; j < region.Hulls.Count; ++j)
            {
                string hullPath = $"GfxWorld.LightRegions[{i}].Hulls[{j}]";
                var hull = region.Hulls[j];
                Exact(hullPath + ".KdopMidPoint", hull.KdopMidPoint.Count, 9);
                Exact(hullPath + ".KdopHalfSize", hull.KdopHalfSize.Count, 9);
                if (hull.Axes.Count != hull.AxisCount)
                    throw new InvalidDataException($"{hullPath}.AxisCount disagrees with its table.");
            }
        }

        Optional(Static + "VisibilityCounts", dpvs.VisibilityCounts.Count, 8);
        if (dpvs.SModelInsts.Count != dpvs.SModelCount || dpvs.SModelDrawInsts.Count != dpvs.SModelCount)
            throw new InvalidDataException("GfxWorld.Dpvs.SModelCount must equal both static-model tables.");
        Match(dpvs.StaticSurfaceCount, dpvs.SortedSurfIndex, "Dpvs.StaticSurfaceCount", "SortedSurfIndex");
        Optional(Dynamic + "DynEntClientWordCount", value.DpvsDyn.DynEntClientWordCount.Count, 2);
        Optional(Dynamic + "DynEntClientCount", value.DpvsDyn.DynEntClientCount.Count, 2);
        for (int i = 0; i < surfaceCount; ++i)
            Exact($"{Static}SurfaceBounds[{i}].InvHighMipRadius", dpvs.SurfaceBounds[i].InvHighMipRadius.Count,
                GfxSurfaceBounds.LayerSlotCount);
    }

    private static bool Empty(GfxWorldAsset world)
    {
        static bool Blank(IReadOnlyList<float> list) => list.All(value => BitConverter.SingleToInt32Bits(value) == 0);
        static bool Zero(params ReadOnlySpan<long> values) => !values.ContainsAnyExcept(0L);

        var planes = world.DpvsPlanes;
        var draw = world.WorldDraw;
        var sun = world.Sun;
        var grid = world.LightGrid;
        var dpvs = world.Dpvs;
        var dyn = world.DpvsDyn;
        return world.BaseName is null &&
            Zero(world.PlaneCount, world.NodeCount, world.SurfaceCount, world.SkyCount) && world.Skies.Count == 0 &&
            Zero(world.SunPrimaryLightIndex, world.PrimaryLightCount, world.SortKeyLitDecal, world.SortKeyEffectDecal, world.SortKeyEffectAuto,
                world.SortKeyDistortion) &&
            planes.CellCount == 0 && planes.Planes.Count == 0 && planes.Nodes.Count == 0 && world.CellTreeCounts.Count == 0 &&
            world.CellTrees.Count == 0 && world.Cells.Count == 0 &&
            Zero(draw.ReflectionProbeCount, draw.LightmapCount, draw.VertexCount, draw.VertexLayerDataSize, draw.IndexCount) &&
            world.Models.Count == 0 && world.MaterialMemory.Count == 0 && world.ShadowGeom.Count == 0 && world.LightRegions.Count == 0 &&
            dpvs.SModelCount == 0 && dpvs.StaticSurfaceCount == 0 && dpvs.Surfaces.Count == 0 && dpvs.SModelDrawInsts.Count == 0 &&
            dyn.DynEntClientCount.All(count => count == 0) &&
            world.HeroOnlyLightCount == 0 && world.HeroOnlyLights.Count == 0 && world.FogTypesAllowed == FogTypesAllowed.None &&
            world.FragmentProgramUploadCapacity == 0 && Blank(world.Mins) && Blank(world.Maxs) && world.Checksum == 0 &&
            !sun.HasValidData && sun.SpriteMaterialPointer.Raw == 0 && sun.SpriteMaterial is null &&
            sun.FlareMaterialPointer.Raw == 0 && sun.FlareMaterial is null &&
            sun.SpriteSize == 0 && sun.FlareMinSize == 0 && sun.FlareMinDot == 0 && sun.FlareMaxSize == 0 &&
            sun.FlareMaxDot == 0 && sun.FlareMaxAlpha == 0 && sun.FlareFadeInTime == 0 && sun.FlareFadeOutTime == 0 &&
            sun.BlindMinDot == 0 && sun.BlindMaxDot == 0 && sun.BlindMaxDarken == 0 && sun.BlindFadeInTime == 0 &&
            sun.BlindFadeOutTime == 0 && sun.GlareMinDot == 0 && sun.GlareMaxDot == 0 && sun.GlareMaxLighten == 0 &&
            sun.GlareFadeInTime == 0 && sun.GlareFadeOutTime == 0 && Blank(sun.SunFxPosition) &&
            Blank(world.OutdoorLookupMatrix) && world.OutdoorImagePointer.Raw == 0 && world.OutdoorImage is null &&
            draw.ReflectionProbeImages.Count == 0 && draw.ReflectionProbeImagePointers.All(ptr => ptr.Raw == 0) &&
            draw.ReflectionProbeOrigins.Count == 0 && draw.ReflectionProbeTextures.Count == 0 &&
            draw.Lightmaps.Count == 0 && draw.LightmapPrimaryTextures.Count == 0 && draw.LightmapSecondaryTextures.Count == 0 &&
            draw.LightmapOverridePrimaryPointer.Raw == 0 && draw.LightmapOverridePrimary is null &&
            draw.LightmapOverrideSecondaryPointer.Raw == 0 && draw.LightmapOverrideSecondary is null &&
            draw.VertexData.PackedVertices.Count == 0 && draw.VertexData.WorldVbHandle == 0 &&
            draw.VertexData.WorldVbOffset == 0 && draw.VertexLayerData.PackedLayerData.Count == 0 &&
            draw.VertexLayerData.LayerVbHandle == 0 && draw.VertexLayerData.LayerVbOffset == 0 &&
            draw.Indices.Count == 0 && draw.IndexBufferRaw == 0 &&
            grid.HasLightRegionsRaw == 0 && grid.SunPrimaryLightIndex == 0 && grid.Mins.All(minimum => minimum == 0) &&
            grid.Maxs.All(maximum => maximum == 0) && grid.RowAxis == GfxLightGridHorizontalAxis.X &&
            grid.ColAxis == GfxLightGridHorizontalAxis.X && grid.RowDataStart.All(start => start == 0) &&
            grid.RawRowDataSize == 0 && grid.RawRowData.All(value => value == 0) &&
            grid.EntryCount == 0 && grid.Entries.Count == 0 && grid.ColorCount == 0 && grid.Colors.Count == 0 &&
            dpvs.LitSurfsBegin == 0 && dpvs.LitSurfsEnd == 0 &&
            dpvs.VisibilityCounts.All(count => count == 0) &&
            dpvs.SModelVisData.Count == 0 && dpvs.SurfaceVisData.Count == 0 && dpvs.SortedSurfIndex.Count == 0 &&
            dpvs.SModelInsts.Count == 0 && dpvs.SurfaceBounds.Count == 0 && dpvs.SurfaceMaterials.Count == 0 &&
            dpvs.SurfaceCastsSunShadow.Count == 0 && dpvs.UsageCount == 0 &&
            dyn.DynEntClientWordCount.All(count => count == 0) &&
            dyn.DynEntCellBits.Count == 0 && dyn.DynEntVisData.Count == 0 && world.MapVertexChecksum == 0 &&
            world.Pad279To27B.All(value => value == 0);
    }
}
