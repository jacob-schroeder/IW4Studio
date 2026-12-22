using IW4.Game.Assets;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Math;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Linker.Contracts;

namespace IW4.Linker.Plans;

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

        private void Byte(byte n) { bytes.WriteByte(n); cursor++; }
        private void Raw(IReadOnlyList<byte> list)
        {
            bytes.WriteBytes(list.ToArray());
            cursor += list.Count;
        }

        private void Shorts(params ReadOnlySpan<ushort> numbers)
        {
            foreach (ushort n in numbers) bytes.WriteUInt16(n);
            cursor += numbers.Length * 2;
        }

        private void Signed(params ReadOnlySpan<int> numbers)
        {
            foreach (int n in numbers) bytes.WriteInt32(n);
            cursor += numbers.Length * 4;
        }

        private void Words(params ReadOnlySpan<uint> numbers)
        {
            foreach (uint n in numbers) bytes.WriteUInt32(n);
            cursor += numbers.Length * 4;
        }

        private void Floats(params ReadOnlySpan<float> numbers)
        {
            foreach (float n in numbers) bytes.WriteSingle(n);
            cursor += numbers.Length * 4;
        }

        private void Vector(string path, IReadOnlyList<float> list, int length = 3)
        {
            Optional(path, list.Count, length);
            if (list.Count == 0) Gap(length * 4);
            else
            {
                foreach (float f in list) bytes.WriteSingle(f);
                cursor += length * 4;
            }
        }

        private void Counts(string path, IReadOnlyList<uint> list, int length = 2)
        {
            Optional(path, list.Count, length);
            if (list.Count == 0) Gap(length * 4);
            else
            {
                foreach (uint n in list) bytes.WriteUInt32(n);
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

        public void Geometry(GfxWorldAsset w)
        {
            Signed(w.PlaneCount, w.NodeCount, w.SurfaceCount);
            Words(w.SkyCount);
            Point(Table(World + "Skies", w.SkiesPointer.Untyped, w.Skies, GfxSky.SerializedSize, (b, sky, path) =>
            {
                b.Signed(sky.SkySurfCount);
                b.Point(b.Table(path + ".SkyStartSurfs", sky.SkyStartSurfsPointer.Untyped, sky.SkyStartSurfs, 4,
                    (r, n, _) => r.Signed(n)));
                b.Asset(path + ".SkyImage", sky.SkyImagePointer.Untyped, sky.SkyImage, XAssetType.Image);
                b.Signed(sky.SkySamplerState);
            }, true));
            Signed(w.SunPrimaryLightIndex, w.PrimaryLightCount, w.SortKeyLitDecal, w.SortKeyEffectDecal,
                w.SortKeyEffectAuto, w.SortKeyDistortion);
            var planes = w.DpvsPlanes;
            Signed(planes.CellCount);
            Point(Table(World + "DpvsPlanes.Planes", planes.PlanesPointer.Untyped, planes.Planes,
                DpvsPlane.SerializedSize, (b, p, _) =>
                {
                    b.Floats(p.NormalX, p.NormalY, p.NormalZ, p.Distance);
                    b.Byte(p.Type);
                    b.Byte(p.SignBits);
                    b.Shorts(p.Pad12);
                }));
            Point(Indices(World + "DpvsPlanes.Nodes", planes.NodesPointer.Untyped, planes.Nodes));
            Reserve(World + "DpvsPlanes.SceneEntCellBits", checked(2048 * planes.CellCount));
            Point(Table(World + "CellTreeCounts", w.CellTreeCountsPointer.Untyped, w.CellTreeCounts,
                GfxCellTreeCount.SerializedSize, (b, c, _) => b.Words(c.AabbTreeCount)));
            Point(Table(World + "CellTrees", w.CellTreesPointer.Untyped, w.CellTrees, GfxCellTree.SerializedSize,
                (b, tree, path) => b.Trees(tree, path + ".AabbTrees"), true, 128));
            Point(Table(World + "Cells", w.CellsPointer.Untyped, w.Cells, GfxCell.SerializedSize, (b, cell, path) =>
            {
                var portals = b.Table(path + ".Portals", cell.PortalsPointer.Untyped, cell.Portals, GfxPortal.SerializedSize,
                    (r, portal, p) =>
                    {
                        var vertices = r.Table(p + ".Vertices", portal.VerticesPointer.Untyped, portal.Vertices,
                            GfxPortalVertex.SerializedSize, (v, pt, _) => v.Floats(pt.X, pt.Y, pt.Z));
                        r.Gap(12);
                        var plane = portal.Plane;
                        r.Floats(plane.NormalX, plane.NormalY, plane.NormalZ, plane.Distance);
                        r.Point(vertices);
                        r.Shorts(portal.CellIndex);
                        r.Byte(portal.VertexCount);
                        r.Byte(portal.Pad23);
                        r.Vector(p + ".HullAxis", portal.HullAxis, 6);
                    }, true);
                var probes = b.Blob(path + ".ReflectionProbes", cell.ReflectionProbesPointer.Untyped, cell.ReflectionProbes);
                b.Box(cell.Bounds);
                b.Signed(cell.PortalCount);
                b.Point(portals);
                b.Byte(cell.ReflectionProbeCount);
                b.Raw(cell.Pad21);
                b.Point(probes);
            }, true));
        }

        private void Trees(GfxCellTree cell, string path)
        {
            LinkStorageTarget? root = null;
            ArraySegment<ushort> source = default;
            bool first = true;
            Point(Table(path, cell.AabbTreesPointer.Untyped, cell.AabbTrees, GfxAabbTree.SerializedSize, (b, row, p) =>
            {
                Field target;
                var field = p + ".SModelIndexes";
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
                    target = b.Indices(field, row.SModelIndexesPointer.Untyped, indices, true);
                    if (first && indices is ArraySegment<ushort> whole)
                        (root, source) = (target.Target, whole);
                }
                first = false;
                b.Box(row.Bounds);
                b.Shorts(row.ChildCount, row.SurfaceCount, row.StartSurfIndex, row.SModelIndexCount);
                b.Point(target);
                b.Signed(row.ChildrenOffset);
            }, true));
        }

        public void Drawing(GfxWorldDraw d)
        {
            Words(d.ReflectionProbeCount);
            var images = d.ReflectionProbeImages;
            var field = Draw + "ReflectionProbeImages";
            var pointer = d.ReflectionProbeImagesPointer.Untyped;
            var pointers = d.ReflectionProbeImagePointers;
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
            Point(Table(Draw + "ReflectionProbeOrigins", d.ReflectionProbeOriginsPointer.Untyped,
                d.ReflectionProbeOrigins, GfxReflectionProbe.SerializedSize, (b, p, _) =>
                    b.Floats(p.OffsetX, p.OffsetY, p.OffsetZ)));
            Reserve(Draw + "ReflectionProbeTextures", checked((int)d.ReflectionProbeCount * GfxTexture.SerializedSize));
            Signed(d.LightmapCount);
            Point(Table(Draw + "Lightmaps", d.LightmapsPointer.Untyped, d.Lightmaps, GfxLightmapArray.SerializedSize,
                (b, map, p) =>
                {
                    b.Asset(p + ".Primary", map.PrimaryPointer.Untyped, map.Primary, XAssetType.Image);
                    b.Asset(p + ".Secondary", map.SecondaryPointer.Untyped, map.Secondary, XAssetType.Image);
                }, true));
            int textureSize = checked(d.LightmapCount * GfxTexture.SerializedSize);
            Reserve(Draw + "LightmapPrimaryTextures", textureSize);
            Reserve(Draw + "LightmapSecondaryTextures", textureSize);
            Asset(Draw + "LightmapOverridePrimary", d.LightmapOverridePrimaryPointer.Untyped,
                d.LightmapOverridePrimary, XAssetType.Image);
            Asset(Draw + "LightmapOverrideSecondary", d.LightmapOverrideSecondaryPointer.Untyped,
                d.LightmapOverrideSecondary, XAssetType.Image);
            Words(d.VertexCount);
            Point(Blob(Draw + "VertexData.PackedVertices", d.VertexData.VerticesPointer.Untyped, d.VertexData.PackedVertices, 16));
            Gap(8);
            Words(d.VertexLayerDataSize);
            Point(Blob(Draw + "VertexLayerData.PackedLayerData", d.VertexLayerData.DataPointer.Untyped,
                d.VertexLayerData.PackedLayerData, layer: true));
            Gap(8);
            Signed(d.IndexCount);
            Point(Indices(Draw + "Indices", d.IndicesPointer.Untyped, d.Indices));
            Gap(4);
        }

        public void Lighting(GfxLightGrid grid)
        {
            Words(grid.HasLightRegionsRaw, grid.SunPrimaryLightIndex);
            foreach (var n in grid.Mins) Shorts(n);
            foreach (var n in grid.Maxs) Shorts(n);
            Words((uint)grid.RowAxis, (uint)grid.ColAxis);
            Point(Indices(Grid + "RowDataStart", grid.RowDataStartPointer.Untyped, grid.RowDataStart));
            Words(grid.RawRowDataSize);
            Point(Blob(Grid + "RawRowData", grid.RawRowDataPointer.Untyped, grid.RawRowData));
            Words(grid.EntryCount);
            Point(Table(Grid + "Entries", grid.EntriesPointer.Untyped, grid.Entries, GfxLightGridEntry.SerializedSize,
                (b, e, _) =>
                {
                    b.Shorts(e.ColorsIndex);
                    b.Byte(e.PrimaryLightIndex);
                    b.Byte(e.NeedsTrace);
                }));
            Words(grid.ColorCount);
            Point(Table(Grid + "Colors", grid.ColorsPointer.Untyped, grid.Colors, GfxLightGridColors.SerializedSize,
                (b, color, p) =>
                {
                    Exact(p + ".RgbBytes", color.RgbBytes.Count, GfxLightGridColors.SerializedSize);
                    b.Raw(color.RgbBytes);
                }));
        }

        public void Environment(GfxWorldAsset w)
        {
            Signed(w.ModelCount);
            Point(Table(World + "Models", w.ModelsPointer.Untyped, w.Models, GfxBrushModel.SerializedSize, (b, m, p) =>
            {
                b.Vector(p + ".WritableMins", m.WritableMins);
                b.Vector(p + ".WritableMaxs", m.WritableMaxs);
                b.Vector(p + ".BoundsMins", m.BoundsMins);
                b.Vector(p + ".BoundsMaxs", m.BoundsMaxs);
                b.Floats(m.Radius);
                b.Shorts(m.SurfaceCount, m.StartSurfIndex);
            }));
            Vector(World + "Mins", w.Mins);
            Vector(World + "Maxs", w.Maxs);
            Words(w.Checksum);
            Signed(w.MaterialMemoryCount);
            Point(Table(World + "MaterialMemory", w.MaterialMemoryPointer.Untyped, w.MaterialMemory,
                MaterialMemory.SerializedSize, (b, m, p) =>
                {
                    b.Asset(p + ".Material", m.MaterialPointer.Untyped, m.Material, XAssetType.Material);
                    b.Signed(m.Memory);
                }, true));
            var s = w.Sun;
            Words(s.HasValidDataRaw);
            Asset(World + "Sun.SpriteMaterial", s.SpriteMaterialPointer.Untyped, s.SpriteMaterial, XAssetType.Material);
            Asset(World + "Sun.FlareMaterial", s.FlareMaterialPointer.Untyped, s.FlareMaterial, XAssetType.Material);
            Floats(s.SpriteSize, s.FlareMinSize, s.FlareMinDot, s.FlareMaxSize, s.FlareMaxDot, s.FlareMaxAlpha);
            Signed(s.FlareFadeInTime, s.FlareFadeOutTime);
            Floats(s.BlindMinDot, s.BlindMaxDot, s.BlindMaxDarken);
            Signed(s.BlindFadeInTime, s.BlindFadeOutTime);
            Floats(s.GlareMinDot, s.GlareMaxDot, s.GlareMaxLighten);
            Signed(s.GlareFadeInTime, s.GlareFadeOutTime);
            Vector(World + "Sun.SunFxPosition", s.SunFxPosition);
            Vector(World + "OutdoorLookupMatrix", w.OutdoorLookupMatrix, 16);
            Asset(World + "OutdoorImage", w.OutdoorImagePointer.Untyped, w.OutdoorImage, XAssetType.Image);
        }

        private static int At(IReadOnlyList<uint> counts, int index) =>
            counts.Count > 0 ? checked((int)counts[index]) : 0;

        public void Shadows(GfxWorldAsset w)
        {
            checked
            {
                int cells = w.DpvsPlanes.CellCount;
                int row = ((cells + 31) >> 5) * 4;
                Reserve(World + "CellCasterBits", cells * row);
                Reserve(World + "CellCasterBits2", row);
                var counts = w.DpvsDyn.DynEntClientCount;
                int models = At(counts, 0), brushes = At(counts, 1);
                int lights = System.Math.Max(0, w.PrimaryLightCount - w.SunPrimaryLightIndex - 1);
                Reserve(World + "SceneDynModels", models * GfxSceneDynModel.SerializedSize);
                Reserve(World + "SceneDynBrushes", brushes * GfxSceneDynBrush.SerializedSize);
                Reserve(World + "PrimaryLightEntityShadowVis", lights * 0x8000);
                Reserve(World + "PrimaryLightDynEntShadowVis0", lights * models * 4);
                Reserve(World + "PrimaryLightDynEntShadowVis1", lights * brushes * 4);
                Reserve(World + "PrimaryLightForModelDynEnt", models, 1);
            }

            Point(Table(World + "ShadowGeom", w.ShadowGeomPointer.Untyped, w.ShadowGeom, GfxShadowGeometry.SerializedSize,
                (b, s, p) =>
                {
                    b.Shorts(s.SurfaceCount, s.SModelCount);
                    b.Point(b.Indices(p + ".SortedSurfIndex", s.SortedSurfIndexPointer.Untyped, s.SortedSurfIndex));
                    b.Point(b.Indices(p + ".SModelIndex", s.SModelIndexPointer.Untyped, s.SModelIndex));
                }, true));
            Point(Table(World + "LightRegions", w.LightRegionPointer.Untyped, w.LightRegions, GfxLightRegion.SerializedSize,
                (b, region, p) =>
                {
                    b.Signed(region.HullCount);
                    b.Point(b.Table(p + ".Hulls", region.HullsPointer.Untyped, region.Hulls, GfxLightRegionHull.SerializedSize,
                        (r, hull, h) =>
                        {
                            r.Vector(h + ".KdopMidPoint", hull.KdopMidPoint, 9);
                            r.Vector(h + ".KdopHalfSize", hull.KdopHalfSize, 9);
                            r.Words(hull.AxisCount);
                            r.Point(r.Table(h + ".Axes", hull.AxesPointer.Untyped, hull.Axes, GfxLightRegionAxis.SerializedSize,
                                (t, a, path) =>
                                {
                                    t.Vector(path + ".Dir", a.Dir);
                                    t.Floats(a.MidPoint, a.HalfSize);
                                }));
                        }, true));
                }, true));
        }

        private void SurfaceData(GfxWorldDpvsStatic d)
        {
            int n = d.Surfaces.Count;
            if (d.SurfaceBounds.Count != n)
                throw new InvalidDataException("GfxWorld.Dpvs authored-surface mapping does not parallel the surface tables.");
            var order = d.GetRuntimeSlotByAuthoredIndex();
            var inverse = new int[n];
            var surfaces = new GfxSurface[n];
            var bounds = new GfxSurfaceBounds[n];
            for (int i = 0; i < n; i++)
            {
                int slot = order[i];
                inverse[slot] = i;
                (surfaces[i], bounds[i]) = (d.Surfaces[slot], d.SurfaceBounds[slot]);
            }
            ushort[] indices = new ushort[d.SortedSurfIndex.Count];
            for (int i = 0; i < indices.Length; ++i)
            {
                int slot = d.SortedSurfIndex[i];
                if (slot >= n)
                    throw new InvalidDataException($"GfxWorld.Dpvs.SortedSurfIndex[{i}] references invalid runtime slot {slot}.");
                indices[i] = checked((ushort)inverse[slot]);
            }
            Point(Indices(Static + "SortedSurfIndex", d.SortedSurfIndexPointer.Untyped, indices));
            Point(Table(Static + "SModelInsts", d.SModelInstsPointer.Untyped, d.SModelInsts,
                GfxStaticModelInst.SerializedSize, (b, m, _) =>
                {
                    b.Box(m.Bounds);
                    var origin = m.LightingOrigin;
                    b.Floats(origin.X, origin.Y, origin.Z);
                }));
            Point(Table(Static + "Surfaces", d.SurfacesPointer.Untyped, surfaces, GfxSurface.SerializedSize, (b, s, p) =>
            {
                var material = FreezeProviderDependency(s.MaterialPointer.Untyped, s.Material,
                    XAssetType.Material, p + ".Material");
                var t = s.Triangles;
                b.Signed(t.VertexLayerData, t.BaseVertex);
                b.Words(t.MinVertexIndex);
                b.Shorts(t.VertexCount, t.TriCount);
                b.Signed(t.BaseIndex);
                b.Provider(material);
                b.Byte(s.LightmapIndex);
                b.Byte(s.ReflectionProbeIndex);
                b.Byte(s.PrimaryLightIndex);
                b.Byte((byte)s.Flags);
            }, true));
            Point(Table(Static + "SurfaceBounds", d.SurfaceBoundsPointer.Untyped, bounds, GfxSurfaceBounds.SerializedSize,
                (b, s, p) =>
                {
                    b.Box(s.Bounds);
                    b.Shorts(s.MipRadius);
                    Exact(p + ".InvHighMipRadius", s.InvHighMipRadius.Count, GfxSurfaceBounds.LayerSlotCount);
                    b.Raw(s.InvHighMipRadius);
                    b.Byte(s.TailPadding);
                }));
            Point(Table(Static + "SModelDrawInsts", d.SModelDrawInstsPointer.Untyped, d.SModelDrawInsts,
                GfxStaticModelDrawInst.SerializedSize, (b, m, p) =>
                {
                    var model = FreezeProviderDependency(m.ModelPointer.Untyped, m.Model, XAssetType.XModel, p + ".Model");
                    var place = m.Placement;
                    b.Vector(p + ".Placement.Origin", place.Origin);
                    b.Counts(p + ".Placement.PackedAxis", place.PackedAxis, 3);
                    b.Floats(place.Scale);
                    b.Provider(model);
                    b.Shorts(m.CullDist, m.LightingHandle);
                    b.Byte(m.ReflectionProbeIndex);
                    b.Byte(m.PrimaryLightIndex);
                    b.Byte((byte)m.Flags);
                    b.Byte(m.FirstMaterialSkinIndex);
                    b.Words(m.GroundLighting.Packed);
                }, true));
        }

        public void Visibility(GfxWorldDpvsStatic d)
        {
            Words(d.SModelCount, d.StaticSurfaceCount, d.LitSurfsBegin, d.LitSurfsEnd);
            Counts(Static + "VisibilityCounts", d.VisibilityCounts, 8);
            var tables = new Block(scope, 20);
            tables.SurfaceData(d);
            int models = At(d.VisibilityCounts, 6), surfaces = At(d.VisibilityCounts, 7);
            for (int i = 0; i < 3; ++i)
                Reserve($"{Static}SModelVisData[{i}]", checked(models * 4), 128);
            for (int i = 0; i < 3; ++i)
                Reserve($"{Static}SurfaceVisData[{i}]", checked(surfaces * 4), 128);
            foreach (var (offset, bind) in tables.links) links.Add((cursor + offset, bind));
            Raw(tables.bytes.Complete());
            Reserve(Static + "SurfaceMaterials", checked(d.Surfaces.Count * GfxMapDrawSurf.SerializedSize), 8);
            Reserve(Static + "SurfaceCastsSunShadow", checked(surfaces * 4), 128);
            Words(d.UsageCount);
        }

        public void Entities(GfxWorldDpvsDynamic d, int cells)
        {
            var counts = d.DynEntClientWordCount;
            Counts(Dynamic + "DynEntClientWordCount", counts);
            Counts(Dynamic + "DynEntClientCount", d.DynEntClientCount);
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

        public void Tail(GfxWorldAsset w)
        {
            Words(w.MapVertexChecksum, w.HeroOnlyLightCount);
            Point(Table(World + "HeroOnlyLights", w.HeroOnlyLightsPointer.Untyped, w.HeroOnlyLights,
                GfxHeroOnlyLight.SerializedSize, (b, l, path) =>
                {
                    b.Byte((byte)l.Type);
                    Exact(path + ".Reserved01To03", l.Reserved01To03.Count, 3);
                    b.Raw(l.Reserved01To03);
                    var c = l.Color;
                    var d = l.Direction;
                    var o = l.Origin;
                    b.Floats(c.X, c.Y, c.Z, d.X, d.Y, d.Z, o.X, o.Y, o.Z,
                        l.Radius, l.CosHalfFovOuter, l.CosHalfFovInner);
                    b.Signed(l.Exponent);
                }));
            Byte((byte)w.FogTypesAllowed);
            if (w.Pad279To27B.Count > 0) Raw(w.Pad279To27B);
            else Gap(3);
            Signed(w.FragmentProgramUploadCapacity);
            int length = checked(w.FragmentProgramUploadCapacity + 4096);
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
        var d = value.Dpvs;
        Match(value.PlaneCount, planes.Planes, "PlaneCount", "DpvsPlanes.Planes");
        Match(value.NodeCount, planes.Nodes, "NodeCount", "DpvsPlanes.Nodes");
        int n = value.SurfaceCount;
        if (n < 0 || n != d.Surfaces.Count || n != d.SurfaceBounds.Count)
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
                var t = trees[j];
                if (t.SModelIndexCount > GfxAabbTree.MaxIndexCount || t.SurfaceCount > GfxAabbTree.MaxIndexCount)
                    throw new InvalidDataException($"GfxWorld.CellTrees[{i}].AabbTrees[{j}] exceeds the PS3 visibility worker's safe index-list limit ({GfxAabbTree.MaxIndexCount}). Coalesce surfaces or split visibility cells before linking.");
                if (t.SModelIndexes.Count != t.SModelIndexCount)
                    throw new InvalidDataException($"GfxWorld.CellTrees[{i}].AabbTrees[{j}].SModelIndexCount disagrees with its index count.");
            }
        }
        for (int i = 0; i < cells; i++)
        {
            var c = value.Cells[i];
            if (c.PortalCount != c.Portals.Count || c.ReflectionProbeCount != c.ReflectionProbes.Count || c.Pad21.Count != 3)
                throw new InvalidDataException($"GfxWorld.Cells[{i}] counts or padding are invalid.");
            for (int j = 0; j < c.Portals.Count; j++)
            {
                var p = c.Portals[j];
                if (p.VertexCount != p.Vertices.Count || p.HullAxis.Count != 6)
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

        var g = value.LightGrid;
        Exact(Grid + "Mins", g.Mins.Count, 3);
        Exact(Grid + "Maxs", g.Maxs.Count, 3);
        const GfxLightGridHorizontalAxis x = GfxLightGridHorizontalAxis.X, y = GfxLightGridHorizontalAxis.Y;
        if ((g.RowAxis, g.ColAxis) is not ((x, y) or (y, x)))
            throw new InvalidDataException("GfxWorld.LightGrid axes must be the complementary X/Y pair.");
        int axis = (int)g.RowAxis;
        int width = checked(g.Maxs[axis] - g.Mins[axis] + 1);
        if (g.RowDataStart.Count != width || g.RawRowDataSize != g.RawRowData.Count ||
            g.EntryCount != g.Entries.Count || g.ColorCount != g.Colors.Count)
            throw new InvalidDataException("GfxWorld.LightGrid scalar counts disagree with their tables.");

        int lights = value.PrimaryLightCount;
        if (lights != value.ShadowGeom.Count || lights != value.LightRegions.Count)
            throw new InvalidDataException("GfxWorld shadow and light-region tables must equal PrimaryLightCount.");
        for (int i = 0; i < lights; ++i)
        {
            var s = value.ShadowGeom[i];
            if (s.SurfaceCount != s.SortedSurfIndex.Count || s.SModelCount != s.SModelIndex.Count)
                throw new InvalidDataException($"GfxWorld.ShadowGeom[{i}] counts disagree with its tables.");
        }
        for (int i = 0; i < lights; ++i)
        {
            var r = value.LightRegions[i];
            if (r.Hulls.Count != r.HullCount)
                throw new InvalidDataException($"GfxWorld.LightRegions[{i}].HullCount disagrees with its table.");
            for (int j = 0; j < r.Hulls.Count; ++j)
            {
                string p = $"GfxWorld.LightRegions[{i}].Hulls[{j}]";
                var h = r.Hulls[j];
                Exact(p + ".KdopMidPoint", h.KdopMidPoint.Count, 9);
                Exact(p + ".KdopHalfSize", h.KdopHalfSize.Count, 9);
                if (h.Axes.Count != h.AxisCount)
                    throw new InvalidDataException($"{p}.AxisCount disagrees with its table.");
            }
        }

        Optional(Static + "VisibilityCounts", d.VisibilityCounts.Count, 8);
        if (d.SModelInsts.Count != d.SModelCount || d.SModelDrawInsts.Count != d.SModelCount)
            throw new InvalidDataException("GfxWorld.Dpvs.SModelCount must equal both static-model tables.");
        Match(d.StaticSurfaceCount, d.SortedSurfIndex, "Dpvs.StaticSurfaceCount", "SortedSurfIndex");
        Optional(Dynamic + "DynEntClientWordCount", value.DpvsDyn.DynEntClientWordCount.Count, 2);
        Optional(Dynamic + "DynEntClientCount", value.DpvsDyn.DynEntClientCount.Count, 2);
        for (int i = 0; i < n; ++i)
            Exact($"{Static}SurfaceBounds[{i}].InvHighMipRadius", d.SurfaceBounds[i].InvHighMipRadius.Count,
                GfxSurfaceBounds.LayerSlotCount);
    }

    private static bool Empty(GfxWorldAsset w)
    {
        static bool Blank(IReadOnlyList<float> list) => list.All(f => BitConverter.SingleToInt32Bits(f) == 0);
        static bool Zero(params ReadOnlySpan<long> values) => !values.ContainsAnyExcept(0L);

        var p = w.DpvsPlanes;
        var draw = w.WorldDraw;
        var s = w.Sun;
        var g = w.LightGrid;
        var d = w.Dpvs;
        var dyn = w.DpvsDyn;
        return w.BaseName is null &&
            Zero(w.PlaneCount, w.NodeCount, w.SurfaceCount, w.SkyCount) && w.Skies.Count == 0 &&
            Zero(w.SunPrimaryLightIndex, w.PrimaryLightCount, w.SortKeyLitDecal, w.SortKeyEffectDecal, w.SortKeyEffectAuto,
                w.SortKeyDistortion) &&
            p.CellCount == 0 && p.Planes.Count == 0 && p.Nodes.Count == 0 && w.CellTreeCounts.Count == 0 &&
            w.CellTrees.Count == 0 && w.Cells.Count == 0 &&
            Zero(draw.ReflectionProbeCount, draw.LightmapCount, draw.VertexCount, draw.VertexLayerDataSize, draw.IndexCount) &&
            w.Models.Count == 0 && w.MaterialMemory.Count == 0 && w.ShadowGeom.Count == 0 && w.LightRegions.Count == 0 &&
            d.SModelCount == 0 && d.StaticSurfaceCount == 0 && d.Surfaces.Count == 0 && d.SModelDrawInsts.Count == 0 &&
            dyn.DynEntClientCount.All(n => n == 0) &&
            w.HeroOnlyLightCount == 0 && w.HeroOnlyLights.Count == 0 && w.FogTypesAllowed == FogTypesAllowed.None &&
            w.FragmentProgramUploadCapacity == 0 && Blank(w.Mins) && Blank(w.Maxs) && w.Checksum == 0 &&
            !s.HasValidData && s.SpriteMaterialPointer.Raw == 0 && s.SpriteMaterial is null &&
            s.FlareMaterialPointer.Raw == 0 && s.FlareMaterial is null &&
            s.SpriteSize == 0 && s.FlareMinSize == 0 && s.FlareMinDot == 0 && s.FlareMaxSize == 0 &&
            s.FlareMaxDot == 0 && s.FlareMaxAlpha == 0 && s.FlareFadeInTime == 0 && s.FlareFadeOutTime == 0 &&
            s.BlindMinDot == 0 && s.BlindMaxDot == 0 && s.BlindMaxDarken == 0 && s.BlindFadeInTime == 0 &&
            s.BlindFadeOutTime == 0 && s.GlareMinDot == 0 && s.GlareMaxDot == 0 && s.GlareMaxLighten == 0 &&
            s.GlareFadeInTime == 0 && s.GlareFadeOutTime == 0 && Blank(s.SunFxPosition) &&
            Blank(w.OutdoorLookupMatrix) && w.OutdoorImagePointer.Raw == 0 && w.OutdoorImage is null &&
            draw.ReflectionProbeImages.Count == 0 && draw.ReflectionProbeImagePointers.All(ptr => ptr.Raw == 0) &&
            draw.ReflectionProbeOrigins.Count == 0 && draw.ReflectionProbeTextures.Count == 0 &&
            draw.Lightmaps.Count == 0 && draw.LightmapPrimaryTextures.Count == 0 && draw.LightmapSecondaryTextures.Count == 0 &&
            draw.LightmapOverridePrimaryPointer.Raw == 0 && draw.LightmapOverridePrimary is null &&
            draw.LightmapOverrideSecondaryPointer.Raw == 0 && draw.LightmapOverrideSecondary is null &&
            draw.VertexData.PackedVertices.Count == 0 && draw.VertexData.WorldVbHandle == 0 &&
            draw.VertexData.WorldVbOffset == 0 && draw.VertexLayerData.PackedLayerData.Count == 0 &&
            draw.VertexLayerData.LayerVbHandle == 0 && draw.VertexLayerData.LayerVbOffset == 0 &&
            draw.Indices.Count == 0 && draw.IndexBufferRaw == 0 &&
            g.HasLightRegionsRaw == 0 && g.SunPrimaryLightIndex == 0 && g.Mins.All(n => n == 0) &&
            g.Maxs.All(n => n == 0) && g.RowAxis == GfxLightGridHorizontalAxis.X &&
            g.ColAxis == GfxLightGridHorizontalAxis.X && g.RowDataStart.All(n => n == 0) &&
            g.RawRowDataSize == 0 && g.RawRowData.All(n => n == 0) &&
            g.EntryCount == 0 && g.Entries.Count == 0 && g.ColorCount == 0 && g.Colors.Count == 0 &&
            d.LitSurfsBegin == 0 && d.LitSurfsEnd == 0 &&
            d.VisibilityCounts.All(n => n == 0) &&
            d.SModelVisData.Count == 0 && d.SurfaceVisData.Count == 0 && d.SortedSurfIndex.Count == 0 &&
            d.SModelInsts.Count == 0 && d.SurfaceBounds.Count == 0 && d.SurfaceMaterials.Count == 0 &&
            d.SurfaceCastsSunShadow.Count == 0 && d.UsageCount == 0 &&
            dyn.DynEntClientWordCount.All(n => n == 0) &&
            dyn.DynEntCellBits.Count == 0 && dyn.DynEntVisData.Count == 0 && w.MapVertexChecksum == 0 &&
            w.Pad279To27B.All(n => n == 0);
    }
}
