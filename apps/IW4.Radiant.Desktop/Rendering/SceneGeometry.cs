using IW4.Formats.SourceFormat.Material;
using IW4.Game.Assets.Material;
using System.Numerics;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.Materials;
using IW4.Radiant.Desktop.Compilation;

namespace IW4.Radiant.Desktop.Rendering;

internal enum CameraMaterialMode { Authoring, Outlines, Game }

internal sealed class SceneGeometry
{
    internal sealed class Workspace
    {
        private readonly Dictionary<string, (List<SceneVertex> Triangles, List<SceneVertex> Lines,
            List<(int Start, int Count, Vector3 Center)> Surfaces)> _materials = new(StringComparer.Ordinal);
        private SceneVertex[]? _spareVertices;
        internal List<SceneVertex> Overlays { get; } = [];

        internal void Begin()
        {
            Overlays.Clear();
            foreach (var material in _materials.Values)
            {
                material.Triangles.Clear();
                material.Lines.Clear();
                material.Surfaces.Clear();
            }
        }

        internal (List<SceneVertex> Triangles, List<SceneVertex> Lines,
            List<(int Start, int Count, Vector3 Center)> Surfaces) Material(string name)
        {
            if (!_materials.TryGetValue(name, out var buffers))
                _materials.Add(name, buffers = ([], [], []));
            return buffers;
        }

        internal SceneVertex[] Rent(int count)
        {
            if (_spareVertices is { } spare && spare.Length >= count &&
                spare.Length <= count + Math.Max(4096, count / 8))
            {
                _spareVertices = null;
                return spare;
            }
            return new SceneVertex[count + Math.Max(4096, count / 64)];
        }

        internal void Release(SceneVertex[] vertices, int currentCount)
        {
            if (vertices.Length > 0)
                _spareVertices = vertices.Length <= currentCount * 2L + 4096 ? vertices : null;
        }

        internal void TrimMaterials(IEnumerable<string> active)
        {
            var keep = active.ToHashSet(StringComparer.Ordinal);
            foreach (string name in _materials.Keys.Where(name => !keep.Contains(name)).ToArray())
                _materials.Remove(name);
            Trim(Overlays);
            foreach (var buffers in _materials.Values)
            {
                Trim(buffers.Triangles);
                Trim(buffers.Lines);
            }

            static void Trim(List<SceneVertex> vertices)
            {
                int reserve = Math.Max(1024, vertices.Count / 16);
                if (vertices.Capacity > vertices.Count + reserve * 2)
                    vertices.Capacity = vertices.Count + reserve;
            }
        }

        internal void Clear()
        {
            _materials.Clear();
            _spareVertices = null;
            Overlays.Clear();
            Overlays.TrimExcess();
        }
    }

    internal sealed class BrushMeshCache
    {
        internal sealed class Polygon(int faceIndex, Vector3[] vertices)
        {
            internal int FaceIndex { get; } = faceIndex;
            internal Vector3[] Vertices { get; } = vertices;
            internal SceneVertex[]? Triangles { get; set; }
            internal SceneVertex[]? Lines { get; set; }
        }

        private readonly record struct FaceKey(Vector3 A, Vector3 B, Vector3 C, string Material, string Projection,
            MapFace.TextureMapping? PreviewMapping)
        {
            internal FaceKey(MapFace face) : this(face.A, face.B, face.C, face.Material, face.Projection, face.PreviewMapping) { }
        }

        private sealed class Entry(FaceKey[] faces, Polygon[] polygons)
        {
            internal FaceKey[] Faces { get; } = faces;
            internal Polygon[] Polygons { get; } = polygons;
            internal long LastUse { get; set; }
        }

        private readonly Dictionary<int, List<Entry>> _entries = [];
        private long _use;
        private int _count;

        internal Polygon[]? Get(MapBrush brush)
        {
            var hash = new HashCode();
            foreach (MapFace face in brush.Faces)
                hash.Add(new FaceKey(face));
            int key = hash.ToHashCode();
            if (_entries.TryGetValue(key, out List<Entry>? bucket))
                foreach (Entry entry in bucket)
                    if (entry.Faces.Length == brush.Faces.Count && entry.Faces.Select((face, index) =>
                            face == new FaceKey(brush.Faces[index])).All(equal => equal))
                    {
                        entry.LastUse = ++_use;
                        return entry.Polygons;
                    }
            FaceKey[] faces = brush.Faces.Select(face => new FaceKey(face)).ToArray();
            Polygon[] polygons = brush.GetPolygons().Select(polygon =>
                new Polygon(brush.Faces.IndexOf(polygon.Face), polygon.Vertices)).ToArray();
            if (polygons.Any(polygon => polygon.FaceIndex < 0)) return null;
            var added = new Entry(faces, polygons) { LastUse = ++_use };
            if (bucket is null) _entries.Add(key, bucket = []);
            bucket.Add(added);
            _count++;
            return polygons;
        }

        internal void Trim(int limit)
        {
            if (_count <= limit) return;
            var oldest = _entries.SelectMany(bucket => bucket.Value.Select(entry => (bucket.Key, Entry: entry)))
                .OrderBy(item => item.Entry.LastUse).Take(_count - limit);
            foreach (var (key, entry) in oldest.ToArray())
            {
                List<Entry> bucket = _entries[key];
                bucket.Remove(entry);
                if (bucket.Count == 0) _entries.Remove(key);
                _count--;
            }
        }

        internal void Clear()
        {
            _entries.Clear();
            _count = 0;
        }
    }

    internal sealed class TerrainMeshCache
    {
        private sealed class Entry(MapTerrain[] sources, SceneVertex[][] parts)
        {
            internal MapTerrain[] Sources { get; } = sources;
            internal SceneVertex[][] Parts { get; } = parts;
            internal long VertexCount { get; } = parts.Sum(part => (long)part.Length);
            internal long LastUse { get; set; }
        }

        private readonly Dictionary<int, List<Entry>> _entries = [];
        private long _use;
        private int _count;
        private long _vertices;

        internal SceneVertex[][] Get(MapEntity entity)
        {
            if (entity.Terrains.Count == 0) return [];
            var hash = new HashCode();
            foreach (MapTerrain terrain in entity.Terrains)
            {
                hash.Add(terrain.IsCurve);
                hash.Add(terrain.Width);
                hash.Add(terrain.Height);
                hash.Add(terrain.Subdivision);
                hash.Add(terrain.Material, StringComparer.Ordinal);
                hash.Add(terrain.Smoothing, StringComparer.Ordinal);
                foreach (Vector3 value in terrain.Vertices) hash.Add(value);
                foreach (Vector2 value in terrain.TextureCoordinates) hash.Add(value);
                foreach (Vector4 value in terrain.Colors) hash.Add(value);
                foreach (int value in terrain.EdgeFlags) hash.Add(value);
            }
            int key = hash.ToHashCode();
            if (_entries.TryGetValue(key, out List<Entry>? bucket))
                foreach (Entry entry in bucket)
                    if (entry.Sources.Length == entity.Terrains.Count &&
                        !entry.Sources.Where((source, index) => !SameTerrain(source, entity.Terrains[index])).Any())
                    {
                        entry.LastUse = ++_use;
                        return entry.Parts;
                    }

            MapTerrain[] surfaces = entity.Terrains.Select(terrain => terrain.GetSurface()).ToArray();
            var normals = new TerrainNormals(surfaces);
            var parts = new SceneVertex[surfaces.Length][];
            for (int partIndex = 0; partIndex < surfaces.Length; partIndex++)
            {
                MapTerrain surface = surfaces[partIndex];
                var triangles = new List<SceneVertex>((surface.Width - 1) * (surface.Height - 1) * 6);
                foreach (var (a, b, c) in surface.GetTriangles())
                {
                    Vector3 p0 = surface.Vertices[a], p1 = surface.Vertices[b], p2 = surface.Vertices[c];
                    Vector3 cross = Vector3.Cross(p1 - p0, p2 - p0);
                    float lengthSquared = cross.LengthSquared();
                    if (!float.IsFinite(lengthSquared) || lengthSquared <= 0.00000001f) continue;
                    Vector3 normal = Vector3.Normalize(cross);
                    Add(a);
                    Add(b);
                    Add(c);

                    void Add(int index)
                    {
                        triangles.Add(new SceneVertex(surface.Vertices[index],
                            normals.At(surface, index, normal) ?? normal,
                            surface.TextureCoordinates[index], surface.Colors[index]));
                    }
                }
                parts[partIndex] = triangles.ToArray();
            }
            var added = new Entry(entity.Terrains.Select(terrain => terrain.Clone()).ToArray(), parts)
                { LastUse = ++_use };
            if (bucket is null) _entries.Add(key, bucket = []);
            bucket.Add(added);
            _count++;
            _vertices += added.VertexCount;
            return parts;
        }

        internal void Trim(int limit, long vertexLimit)
        {
            if (_count <= limit && _vertices <= vertexLimit) return;
            var oldest = _entries.SelectMany(bucket => bucket.Value.Select(entry => (bucket.Key, Entry: entry)))
                .OrderBy(item => item.Entry.LastUse).ToArray();
            foreach (var (key, entry) in oldest)
            {
                if (_count <= limit && _vertices <= vertexLimit) break;
                List<Entry> bucket = _entries[key];
                bucket.Remove(entry);
                if (bucket.Count == 0) _entries.Remove(key);
                _count--;
                _vertices -= entry.VertexCount;
            }
        }

        internal void Clear()
        {
            _entries.Clear();
            _count = 0;
            _vertices = 0;
        }

        private static bool SameTerrain(MapTerrain left, MapTerrain right) =>
            left.IsCurve == right.IsCurve && left.Width == right.Width && left.Height == right.Height &&
            left.Subdivision == right.Subdivision && left.Material == right.Material &&
            left.Smoothing == right.Smoothing && left.Vertices.AsSpan().SequenceEqual(right.Vertices) &&
            left.TextureCoordinates.AsSpan().SequenceEqual(right.TextureCoordinates) &&
            left.Colors.AsSpan().SequenceEqual(right.Colors) &&
            left.EdgeFlags.AsSpan().SequenceEqual(right.EdgeFlags);
    }

    internal SceneVertex[] Vertices { get; }
    internal int VertexCount { get; }
    internal Dictionary<int, Vector3> SurfaceCenters { get; } = [];
    internal Dictionary<string, SceneTerrainBlend> TerrainBlends { get; } = new(StringComparer.Ordinal);
    internal List<(string Material, int Start, int Count, int WireStart, int WireCount)> Batches { get; } = [];
    internal int GlyphStart { get; }
    internal int GlyphCount { get; }
    internal int GridStart { get; }
    internal int GridCount { get; }
    internal int HighlightStart { get; }
    internal int HighlightCount { get; }
    internal int OutlineStart { get; }
    internal int OutlineCount { get; }
    internal int AxesStart { get; }
    internal int AxesCount { get; }
    internal int LeakPathStart { get; }
    internal int LeakPathCount { get; }
    internal List<(MapEntity Owner, string Material, int Start, int Count, int WireStart, int WireCount)> PhysicsBatches { get; } = [];
    internal List<(MapEntity Owner, int Start, int Count)> PhysicsOutlines { get; } = [];

    internal SceneGeometry(EditorScene editor, TransformMode transformMode, EditorTool tool,
        Func<string, MaterialSource?>? resolveMaterial, LeakPath? leakPath, int leakPointIndex,
        bool outlineFxMarkers, bool previewWater, Workspace workspace, BrushMeshCache brushCache, TerrainMeshCache terrainCache,
        MapStageLighting? stages = null, CameraMaterialMode materialMode = CameraMaterialMode.Authoring,
        bool blendTerrain = false)
    {
        workspace.Begin();
        MapDocument document = editor.Document;
        WaterShoreGeometry? shore = null;
        var staticBrushes = previewWater
            ? document.Entities.Where(entity => entity.ClassName is "worldspawn" or "func_group")
                .SelectMany(entity => entity.Brushes).ToHashSet()
            : null;
        EditorSelection selection = editor.Selection;
        var selectedObjects = selection.WholeObjects();
        var selectedFaces = selection.Items.OfType<BrushFaceSelection>().Select(face => face.Face).ToHashSet();
        IReadOnlyDictionary<MapEntity, MapEntity>? physicsPoses = editor.PhysicsPlacementPreview;
        var materials = new Dictionary<string, (List<SceneVertex> Triangles, List<SceneVertex> Lines, List<(int Start, int Count, Vector3 Center)> Surfaces)>(StringComparer.Ordinal);
        var physicsMaterials = new Dictionary<MapEntity, Dictionary<string, (List<SceneVertex> Triangles, List<SceneVertex> Lines,
            List<(int Start, int Count, Vector3 Center)> Surfaces)>>(ReferenceEqualityComparer.Instance);
        var physicsOutlines = new Dictionary<MapEntity, List<SceneVertex>>(ReferenceEqualityComparer.Instance);
        var highlights = new List<SceneVertex>();
        var outlines = new List<SceneVertex>();
        var highlight = new Vector3(1, 0.65f, 0.18f);
        var clipColor = new Vector3(0.85f, 0.35f, 0.85f);
        var ladderColor = new Vector3(0.95f, 0.8f, 0.2f);
        var caulkColor = new Vector3(0.45f, 0.68f, 0.72f);
        var wireColor = new Vector3(0.48f, 0.51f, 0.55f);
        bool ShowWires(MaterialSource? source) => materialMode == CameraMaterialMode.Outlines ||
            materialMode == CameraMaterialMode.Authoring && source?.IsSky == true;
        var faceMaterials = new Dictionary<string, (MaterialSource? Source, bool DrawAsHelper)>(StringComparer.Ordinal);
        var volumeOwners = new Dictionary<MapBrush, MapEntity>(ReferenceEqualityComparer.Instance);
        foreach (MapEntity entity in document.Entities.Where(GameplayEntityEditing.IsBrushVolume))
            foreach (MapBrush brush in entity.Brushes) volumeOwners.TryAdd(brush, entity);
        foreach (var brush in document.Brushes.Concat(editor.ShatterFragments?.Keys ?? []))
        {
            if (editor.IsShatterSource(brush)) continue;
            volumeOwners.TryGetValue(brush, out MapEntity? volumeOwner);
            if (volumeOwner is not null && materialMode == CameraMaterialMode.Game) continue;
            bool glass = BrushGlass.IsGlass(brush);
            if (glass && volumeOwner is null && TryAddGlassPane(brush)) continue;
            BrushMeshCache.Polygon[]? cached = glass || editor.PhysicsPlacementOwner(brush) is not null ||
                editor.ShatterFragmentOwner(brush) is not null ? null : brushCache.Get(brush);
            IReadOnlyList<MapPolygon> polygons = cached is null ? brush.GetPolygons() :
                cached.Select(polygon => new MapPolygon(brush.Faces[polygon.FaceIndex], polygon.Vertices)).ToArray();
            for (int polygonIndex = 0; polygonIndex < polygons.Count; polygonIndex++)
            {
                MapPolygon polygon = polygons[polygonIndex];
                MapEntity? physicsOwner = editor.PhysicsPlacementOwner(brush) ?? editor.ShatterFragmentOwner(brush);
                List<SceneVertex> ownerOutlines = physicsOwner is null ? outlines : GetPhysicsOutlines(physicsOwner);
                bool faceSelected = selectedFaces.Contains(polygon.Face);
                bool selected = editor.ShatterFragmentOwner(brush) is null &&
                    (selectedObjects.Contains(brush) || faceSelected);
                string material = polygon.Face.Material;
                var (source, helperMaterial) = FaceMaterial(material);
                bool drawAsHelper = volumeOwner is not null && materialMode != CameraMaterialMode.Authoring || helperMaterial;
                if (drawAsHelper && materialMode == CameraMaterialMode.Game) continue;
                if (faceSelected && physicsOwner is null) AddHighlight(polygon);
                if (drawAsHelper || !OceanSurfaceGeometry.IsVisibleSurface(polygon, source?.IsWater == true))
                {
                    for (int index = 0; index < polygon.Vertices.Length; index++)
                        AddLine(ownerOutlines, polygon.Vertices[index], polygon.Vertices[(index + 1) % polygon.Vertices.Length],
                            selected ? highlight : volumeOwner is { ClassName: "stage" } ? ladderColor :
                                volumeOwner is { ClassName: "info_volume" } ? caulkColor :
                                volumeOwner is not null ? clipColor :
                                ClipBrushMaterial.IsLadder(polygon.Face.Material) ? ladderColor :
                                CaulkMaterial.IsCaulk(polygon.Face.Material) ? caulkColor :
                                source?.IsWater == true ? wireColor : clipColor);
                    continue;
                }
                var geometry = GetMaterialGeometry(material, physicsOwner);
                int start = geometry.Triangles.Count;
                IReadOnlyList<(Vector3 A, Vector3 B)>? contacts = null;
                bool water = previewWater && source?.IsWater == true;
                if (water && staticBrushes?.Contains(brush) == true)
                {
                    shore ??= new WaterShoreGeometry(document, name => resolveMaterial?.Invoke(name));
                    contacts = shore.Contacts(polygon);
                }
                BrushMeshCache.Polygon? mesh = cached?[polygonIndex];
                if (mesh is not null && !water && source?.Ocean is null)
                {
                    if (mesh.Triangles is null)
                    {
                        var triangles = new List<SceneVertex>();
                        var lines = new List<SceneVertex>();
                        AddPolygon(polygon, triangles, Vector3.One, null, lines);
                        mesh.Triangles = triangles.ToArray();
                        mesh.Lines = lines.ToArray();
                    }
                    geometry.Triangles.AddRange(mesh.Triangles);
                    if (ShowWires(source) && mesh.Lines is { } cachedLines)
                        geometry.Lines.AddRange(cachedLines);
                    if (selected)
                        for (int index = 0; index < polygon.Vertices.Length; index++)
                            AddLine(ownerOutlines, polygon.Vertices[index],
                                polygon.Vertices[(index + 1) % polygon.Vertices.Length], highlight);
                }
                else
                    AddPolygon(polygon, geometry.Triangles, Vector3.One, selected ? highlight : null,
                        ShowWires(source) ? geometry.Lines : null,
                        ownerOutlines, previewWater ? source?.Ocean : null, contacts);
                RecordSurface(polygon, geometry.Triangles, geometry.Surfaces, start, water, Vector3.Zero);
            }
        }
        long terrainVertexCount = 0;
        foreach (MapEntity entity in document.Entities)
        {
            SceneVertex[][] parts = terrainCache.Get(entity);
            foreach (var vertices in parts) terrainVertexCount += vertices.Length;
            for (int partIndex = 0; partIndex < parts.Length; partIndex++)
            {
                MapTerrain terrain = entity.Terrains[partIndex];
                SceneVertex[] triangles = parts[partIndex];
                var (source, drawAsHelper) = FaceMaterial(terrain.Material);
                if (drawAsHelper)
                {
                    if (materialMode == CameraMaterialMode.Game) continue;
                    Vector3 color = selectedObjects.Contains(terrain) ? highlight : clipColor;
                    AddTerrainEdges(outlines, triangles, color);
                    continue;
                }
                var blend = blendTerrain && stages is null
                    ? SceneTerrainBlend.Match(entity.Terrains, partIndex, source, resolveMaterial)
                    : null;
                string material = blend?.Key ?? terrain.Material;
                var geometry = GetMaterialGeometry(material);
                bool selected = selectedObjects.Contains(terrain);
                if (blend is not null)
                {
                    TerrainBlends.TryAdd(material, blend);
                    var first = parts[++partIndex];
                    selected |= selectedObjects.Contains(entity.Terrains[partIndex]);
                    SceneVertex[]? second = null;
                    if (blend.Second is not null)
                    {
                        second = parts[++partIndex];
                        selected |= selectedObjects.Contains(entity.Terrains[partIndex]);
                    }
                    for (int i = 0; i < triangles.Length; i++)
                        geometry.Triangles.Add(SceneTerrainBlend.Combine(triangles[i], first[i], second?[i] ?? default));
                }
                else if (stages is null) geometry.Triangles.AddRange(triangles);
                else for (int index = 0; index < triangles.Length; index += 3)
                {
                    byte sunIndex = stages.SunIndexAt(SceneVertex.TriangleCenter(triangles, index));
                    for (int corner = 0; corner < 3; corner++)
                        geometry.Triangles.Add(triangles[index + corner].WithSunIndex(sunIndex));
                }
                if (ShowWires(source)) AddTerrainEdges(geometry.Lines, triangles, wireColor);
                if (selected) AddTerrainEdges(outlines, triangles, highlight);
            }
        }
        foreach (MapEntity entity in document.Entities.Where(XModelGeometry.IsModel))
            if (editor.ResolveModel?.Invoke(entity.Properties["model"]) is { } model)
            {
                MapEntity? physicsOwner = editor.PhysicsPlacementOwner(entity);
                if (physicsOwner is null && editor.DestructiblePreviewEntity is not null &&
                    editor.DestructiblePreviewModel is not null && editor.DestructiblePreviewSource is { } original &&
                    ReferenceEquals(editor.Owner(entity), original)) continue;
                List<SceneVertex> ownerOutlines = physicsOwner is null ? outlines : GetPhysicsOutlines(physicsOwner);
                bool selectedModel = selectedObjects.Contains(entity);
                byte modelSunIndex = stages?.SunIndexAt(Vector3.Transform(
                    model.Bounds.Min * 0.5f + model.Bounds.Max * 0.5f, XModelGeometry.Transform(entity))) ?? (byte)1;
                string? lastMaterial = null;
                bool drawAsHelper = false;
                bool modelWires = false;
                foreach (var triangle in XModelGeometry.GetTriangles(entity, model))
                {
                    if (triangle.Material != lastMaterial)
                    {
                        lastMaterial = triangle.Material;
                        var material = FaceMaterial(lastMaterial);
                        drawAsHelper = material.DrawAsHelper;
                        modelWires = ShowWires(material.Source);
                    }
                    Vector3 a = triangle.A.Position, b = triangle.B.Position, c = triangle.C.Position;
                    if (drawAsHelper)
                    {
                        if (materialMode == CameraMaterialMode.Game) continue;
                        Vector3 color = selectedModel ? highlight : clipColor;
                        AddLine(ownerOutlines, a, b, color);
                        AddLine(ownerOutlines, b, c, color);
                        AddLine(ownerOutlines, c, a, color);
                        continue;
                    }
                    var geometry = GetMaterialGeometry(triangle.Material, physicsOwner);
                    geometry.Triangles.AddRange([triangle.A.WithSunIndex(modelSunIndex),
                        triangle.B.WithSunIndex(modelSunIndex), triangle.C.WithSunIndex(modelSunIndex)]);
                    if (modelWires)
                    {
                        AddLine(geometry.Lines, a, b, wireColor);
                        AddLine(geometry.Lines, b, c, wireColor);
                        AddLine(geometry.Lines, c, a, wireColor);
                    }
                    if (selectedModel)
                    {
                        AddLine(ownerOutlines, a, b, highlight);
                        AddLine(ownerOutlines, b, c, highlight);
                        AddLine(ownerOutlines, c, a, highlight);
                    }
                }
            }
        var all = workspace.Overlays;
        int staticCount = 0;
        foreach (var material in materials)
        {
            int start = staticCount;
            staticCount += material.Value.Triangles.Count;
            foreach (var surface in material.Value.Surfaces)
                for (int vertex = surface.Start; vertex < surface.Start + surface.Count; vertex += 3)
                    SurfaceCenters.Add(start + vertex, surface.Center);
            int wireStart = staticCount;
            staticCount += material.Value.Lines.Count;
            Batches.Add((material.Key, start, material.Value.Triangles.Count, wireStart, material.Value.Lines.Count));
        }
        foreach (var owner in physicsMaterials)
        foreach (var material in owner.Value)
        {
            int start = staticCount;
            staticCount += material.Value.Triangles.Count;
            int wireStart = staticCount;
            staticCount += material.Value.Lines.Count;
            PhysicsBatches.Add((owner.Key, material.Key, start, material.Value.Triangles.Count,
                wireStart, material.Value.Lines.Count));
        }
        GlyphStart = staticCount + all.Count;
        foreach (var entity in document.Entities.Where(entity => PointEntityGeometry.IsPointEntity(entity) &&
                     (!XModelGeometry.IsModel(entity) || editor.ResolveModel?.Invoke(entity.Properties["model"]) is null)))
        {
            bool selected = selectedObjects.Contains(entity);
            if (MistPainting.IsPainted(entity) && !selected)
            {
                if (editor.MistPaintingActive)
                    foreach (var line in PointEntityGeometry.GetMistGuideLines(entity))
                        AddLine(outlines, line.A, line.B, new Vector3(0.55f, 0.78f, 0.82f));
                continue;
            }
            bool missingModel = XModelGeometry.IsModel(entity);
            Vector3 color = missingModel ? Vector3.UnitX :
                entity.ClassName == "light" ? new(1, 0.85f, 0.35f) :
                entity.ClassName == "fx_origin" && entity.Properties.GetValueOrDefault("is_sound") == "1"
                    ? new(0.48f, 0.74f, 0.88f) :
                entity.ClassName == "fx_origin" ? new(0.91f, 0.71f, 0.42f) : new(0.35f, 0.8f, 0.95f);
            if (!missingModel && entity.ClassName == "trigger_radius")
            {
                foreach (var line in PointEntityGeometry.GetRadiusLines(entity))
                    AddLine(outlines, line.A, line.B, selectedObjects.Contains(entity) ? highlight : color);
                continue;
            }
            if (selectedObjects.Contains(entity))
                foreach (var line in PointEntityGeometry.GetSoundRangeLines(entity))
                    AddLine(outlines, line.A, line.B, color);
            foreach (var polygon in PointEntityGeometry.CreateBrush(entity).GetPolygons())
            {
                if (outlineFxMarkers && entity.ClassName == "fx_origin" &&
                    entity.Properties.GetValueOrDefault("is_sound") != "1")
                {
                    for (int index = 0; index < polygon.Vertices.Length; index++)
                        AddLine(outlines, polygon.Vertices[index],
                            polygon.Vertices[(index + 1) % polygon.Vertices.Length],
                            selectedObjects.Contains(entity) ? highlight : color);
                }
                else AddPolygon(polygon, all, color, selectedObjects.Contains(entity) ? highlight : color * 0.6f);
            }
            AddSpawnArrow(all, entity);
        }
        GlyphCount = staticCount + all.Count - GlyphStart;
        GridStart = staticCount + all.Count;
        for (int offset = -8192; offset <= 8192; offset += 128)
        {
            Vector3 color = offset % 1024 == 0 ? new(0.2f, 0.22f, 0.25f) : new(0.13f, 0.15f, 0.18f);
            AddLine(all, new Vector3(offset, -8192, 0), new Vector3(offset, 8192, 0),
                offset == 0 ? new Vector3(0.22f, 0.4f, 0.27f) : color);
            AddLine(all, new Vector3(-8192, offset, 0), new Vector3(8192, offset, 0),
                offset == 0 ? new Vector3(0.45f, 0.23f, 0.23f) : color);
        }
        GridCount = staticCount + all.Count - GridStart;
        HighlightStart = staticCount + all.Count;
        all.AddRange(highlights);
        HighlightCount = staticCount + all.Count - HighlightStart;
        OutlineStart = staticCount + all.Count;
        all.AddRange(outlines);
        OutlineCount = staticCount + all.Count - OutlineStart;
        foreach (var owner in physicsOutlines)
        {
            int start = staticCount + all.Count;
            all.AddRange(owner.Value);
            PhysicsOutlines.Add((owner.Key, start, owner.Value.Count));
        }
        AxesStart = staticCount + all.Count;
        MapEntity? selectedVehicle = selection.Items.OfType<MapEntity>().FirstOrDefault(VehiclePathPreview.IsNode);
        AddEntityConnections(all, document, selection, editor, selectedVehicle is not null);
        if (selectedVehicle is not null) AddVehiclePathPreview(all, document, selectedVehicle);
        foreach (MapEntity light in selection.Items.OfType<MapEntity>().Where(entity => entity.ClassName == "light"))
            AddLightInfluence(all, editor, light);
        if (tool == EditorTool.Vertex)
            foreach (object handle in SelectionGeometry.GetVertexHandles(selection))
            {
                if (SelectionGeometry.Bounds(handle) is not { } pointBounds) continue;
                Vector3 point = pointBounds.Min;
                Vector3 color = handle is TerrainVertexSelection terrainVertex && editor.IsPatchVertexLocked(terrainVertex)
                    ? new Vector3(1, 0.2f, 0.2f)
                    : selection.Contains(handle) ? highlight : new Vector3(0.65f, 0.9f, 1);
                const float radius = 3;
                AddLine(all, point - Vector3.UnitX * radius, point + Vector3.UnitX * radius, color);
                AddLine(all, point - Vector3.UnitY * radius, point + Vector3.UnitY * radius, color);
                AddLine(all, point - Vector3.UnitZ * radius, point + Vector3.UnitZ * radius, color);
            }
        if (physicsPoses is null && tool is (EditorTool.Select or EditorTool.Vertex) && selection.Count > 0 &&
            selection.Items.All(SelectionGeometry.CanTransform) && editor.Bounds(selection.Items) is { } selectionBounds)
            AddTransformGizmo(all, selectionBounds, transformMode);
        AxesCount = staticCount + all.Count - AxesStart;
        LeakPathStart = staticCount + all.Count;
        if (leakPath is { } path)
        {
            Vector3 red = new(1, 0.12f, 0.12f);
            for (int index = 1; index < path.Points.Count; index++)
                AddLine(all, path.Points[index - 1], path.Points[index], red);
            Vector3 point = path.Points[leakPointIndex];
            const float radius = 8;
            AddLine(all, point - Vector3.UnitX * radius, point + Vector3.UnitX * radius, red);
            AddLine(all, point - Vector3.UnitY * radius, point + Vector3.UnitY * radius, red);
            AddLine(all, point - Vector3.UnitZ * radius, point + Vector3.UnitZ * radius, red);
        }
        LeakPathCount = staticCount + all.Count - LeakPathStart;
        VertexCount = staticCount + all.Count;
        Vertices = workspace.Rent(VertexCount);
        int copyOffset = 0;
        foreach (var material in materials.Values)
        {
            material.Triangles.CopyTo(Vertices, copyOffset);
            copyOffset += material.Triangles.Count;
            material.Lines.CopyTo(Vertices, copyOffset);
            copyOffset += material.Lines.Count;
        }
        foreach (var owner in physicsMaterials.Values)
        foreach (var material in owner.Values)
        {
            material.Triangles.CopyTo(Vertices, copyOffset);
            copyOffset += material.Triangles.Count;
            material.Lines.CopyTo(Vertices, copyOffset);
            copyOffset += material.Lines.Count;
        }
        all.CopyTo(Vertices, copyOffset);
        workspace.TrimMaterials(materials.Keys);
        brushCache.Trim(document.Brushes.Count() + 128);
        terrainCache.Trim(document.Entities.Count(entity => entity.Terrains.Count != 0) + 2,
            terrainVertexCount * 2 + 65536);

        (MaterialSource? Source, bool DrawAsHelper) FaceMaterial(string name)
        {
            if (faceMaterials.TryGetValue(name, out var result)) return result;
            MaterialSource? source = resolveMaterial?.Invoke(name);
            bool helper = MaterialSource.IsEditorOnlyMaterial(name, source) &&
                (materialMode != CameraMaterialMode.Authoring || source?.HasPreviewImage != true);
            return faceMaterials[name] = (source, helper);
        }

        void RecordSurface(MapPolygon polygon, List<SceneVertex> vertices,
            List<(int Start, int Count, Vector3 Center)> surfaces, int start, bool water, Vector3 offset)
        {
            if (!water && stages is null) return;
            Vector3 center = polygon.Vertices.Aggregate(Vector3.Zero, (sum, vertex) => sum + vertex) /
                polygon.Vertices.Length + offset;
            if (water) surfaces.Add((start, vertices.Count - start, center));
            byte sunIndex = stages?.SunIndexAt(center) ?? (byte)1;
            if (sunIndex == 1) return; // Scene vertices start with the world sun.
            for (int index = start; index < vertices.Count; index++)
                vertices[index] = vertices[index].WithSunIndex(sunIndex);
        }

        bool TryAddGlassPane(MapBrush brush)
        {
            MapPolygon pane;
            float thickness;
            try { (pane, thickness) = BrushGlass.ReadPane(brush); }
            catch (Exception exception) when (exception is ArgumentException or InvalidDataException or NotSupportedException)
            {
                // Keep unsupported panes editable with their ordinary brush geometry.
                return false;
            }

            if (FaceMaterial(pane.Face.Material).DrawAsHelper) return false;
            MapEntity? owner = editor.PhysicsPlacementOwner(brush);
            var geometry = GetMaterialGeometry(pane.Face.Material, owner);
            int start = geometry.Triangles.Count;
            Vector3 offset = -pane.Face.Normal * (thickness * 0.5f);
            // Native glass keeps its face UVs on a centered 2D outline, with depth stored separately.
            AddPolygon(pane, geometry.Triangles, Vector3.One, null);
            int end = geometry.Triangles.Count;
            for (int index = start; index < end; index++)
            {
                SceneVertex vertex = geometry.Triangles[index];
                geometry.Triangles[index] = new SceneVertex(vertex.Position + offset, vertex.Normal, vertex.Uv, vertex.Color);
            }
            MaterialSource? source = resolveMaterial?.Invoke(pane.Face.Material);
            MaterialSurfaceState surface = source?.Surface ?? MaterialSurfaceState.Opaque;
            if (surface.CullFace != GfxCullFace.None)
                for (int index = start; index < end; index += 3)
                    for (int corner = 2; corner >= 0; corner--)
                    {
                        SceneVertex vertex = geometry.Triangles[index + corner];
                        geometry.Triangles.Add(new SceneVertex(vertex.Position, -vertex.Normal, vertex.Uv, vertex.Color));
                    }
            RecordSurface(pane, geometry.Triangles, geometry.Surfaces, start, previewWater && source?.IsWater == true, offset);
            if (ShowWires(source))
                for (int index = 0; index < pane.Vertices.Length; index++)
                    AddLine(geometry.Lines, pane.Vertices[index] + offset,
                        pane.Vertices[(index + 1) % pane.Vertices.Length] + offset, wireColor);
            // Retain the authored bounds and individual face highlights for brush editing.
            List<SceneVertex> ownerOutlines = owner is null ? outlines : GetPhysicsOutlines(owner);
            foreach (MapPolygon polygon in brush.GetPolygons())
            {
                if (materialMode == CameraMaterialMode.Game && FaceMaterial(polygon.Face.Material).DrawAsHelper) continue;
                bool faceSelected = selectedFaces.Contains(polygon.Face);
                if (faceSelected && owner is null) AddHighlight(polygon);
                if (!selectedObjects.Contains(brush) && !faceSelected) continue;
                for (int index = 0; index < polygon.Vertices.Length; index++)
                    AddLine(ownerOutlines, polygon.Vertices[index],
                        polygon.Vertices[(index + 1) % polygon.Vertices.Length], highlight);
            }
            return true;
        }

        void AddPolygon(MapPolygon polygon, List<SceneVertex> vertices, Vector3 color, Vector3? outlineColor,
            List<SceneVertex>? wireframe = null, List<SceneVertex>? ownerOutline = null, OceanWaveSettings? ocean = null,
            IReadOnlyList<(Vector3 A, Vector3 B)>? contacts = null)
        {
            Vector3 normal = polygon.Face.Normal;
            var projection = polygon.Face.GetMapping(normal);
            foreach (MapPolygon tile in OceanSurfaceGeometry.Subdivide(polygon, ocean, contacts, contacts is null ? null : shore))
            for (int i = 1; i < tile.Vertices.Length - 1; i++)
            {
                Add(tile.Vertices[0]);
                Add(tile.Vertices[i]);
                Add(tile.Vertices[i + 1]);
            }
            for (int i = 0; i < polygon.Vertices.Length; i++)
            {
                Vector3 a = polygon.Vertices[i], b = polygon.Vertices[(i + 1) % polygon.Vertices.Length];
                if (outlineColor is { } lineColor)
                    AddLine(ownerOutline ?? outlines, a, b, lineColor);
                if (wireframe is not null)
                    AddLine(wireframe, a, b, wireColor);
            }

            void Add(Vector3 position)
            {
                Vector4 vertexColor = ocean is null ? new Vector4(color, 1) : OceanSurfaceGeometry.VertexColor(polygon, ocean, position, contacts is null ? null : shore);
                if (contacts is not null && ocean is null) vertexColor.W = WaterShoreGeometry.VertexAlpha(position, contacts);
                vertices.Add(new SceneVertex(position, normal,
                    ProjectUv(projection, position), vertexColor));
            }
        }

        void AddHighlight(MapPolygon polygon)
        {
            Vector3 normal = polygon.Face.Normal;
            Vector4 color = new(highlight, 0.32f);
            for (int index = 1; index < polygon.Vertices.Length - 1; index++)
            {
                Add(polygon.Vertices[0]);
                Add(polygon.Vertices[index]);
                Add(polygon.Vertices[index + 1]);
            }

            void Add(Vector3 position) => highlights.Add(new SceneVertex(position, normal, Vector2.Zero, color));
        }

        List<SceneVertex> GetPhysicsOutlines(MapEntity owner)
        {
            if (!physicsOutlines.TryGetValue(owner, out var vertices))
                physicsOutlines.Add(owner, vertices = []);
            return vertices;
        }

        (List<SceneVertex> Triangles, List<SceneVertex> Lines, List<(int Start, int Count, Vector3 Center)> Surfaces) GetMaterialGeometry(
            string material, MapEntity? physicsOwner = null)
        {
            var target = materials;
            if (physicsOwner is not null)
            {
                if (!physicsMaterials.TryGetValue(physicsOwner, out target))
                    physicsMaterials.Add(physicsOwner, target = new(StringComparer.Ordinal));
            }
            if (!target.TryGetValue(material, out var geometry))
                target.Add(material, geometry = physicsOwner is null ? workspace.Material(material) : ([], [], []));
            return geometry;
        }

    }

    private static void AddSpawnArrow(List<SceneVertex> vertices, MapEntity entity)
    {
        Vector3[] arrow = PointEntityGeometry.GetSpawnArrow(entity);
        if (arrow.Length == 0) return;
        // Filled head and shaft sit just above the cube's top, with the same depth occlusion.
        ReadOnlySpan<int> indices = [0, 1, 6, 2, 3, 4, 2, 4, 5];
        foreach (int index in indices)
            vertices.Add(new SceneVertex(arrow[index], Vector3.UnitZ, Vector2.Zero,
                new Vector3(0.035f, 0.065f, 0.1f)));
    }

    private static void AddLightInfluence(List<SceneVertex> vertices, EditorScene scene, MapEntity light)
    {
        foreach (var line in LightInfluenceGeometry.GetLines(scene, light))
            AddLine(vertices, line.A, line.B, line.Color);
    }

    private static Vector2 ProjectUv((Vector3 U, Vector3 V, Vector2 Offset) mapping, Vector3 point) =>
        new Vector2(Vector3.Dot(point, mapping.U), Vector3.Dot(point, mapping.V)) + mapping.Offset;

    private static void AddTransformGizmo(List<SceneVertex> vertices,
        (Vector3 Min, Vector3 Max) bounds, TransformMode mode)
    {
        foreach (var line in TransformGizmoGeometry.GetLines(bounds, mode))
            AddLine(vertices, line.A, line.B, line.Color);
    }

    private static void AddTerrainEdges(List<SceneVertex> lines, ReadOnlySpan<SceneVertex> triangles, Vector3 color)
    {
        for (int i = 0; i < triangles.Length; i += 3)
        {
            Vector3 a = triangles[i].Position, b = triangles[i + 1].Position, c = triangles[i + 2].Position;
            AddLine(lines, a, b, color);
            AddLine(lines, b, c, color);
            AddLine(lines, c, a, color);
        }
    }

    private static void AddLine(List<SceneVertex> vertices, Vector3 a, Vector3 b, Vector3 color)
    {
        vertices.Add(new SceneVertex(a, Vector3.UnitZ, Vector2.Zero, color));
        vertices.Add(new SceneVertex(b, Vector3.UnitZ, Vector2.Zero, color));
    }

    private static void AddEntityConnections(List<SceneVertex> vertices, MapDocument document, EditorSelection selection,
        EditorScene editor, bool vehiclePreview)
    {
        foreach (MapEntity source in document.Entities)
        {
            if (vehiclePreview && VehiclePathPreview.IsNode(source)) continue;
            foreach (MapEntity destination in editor.ResolveTargets(source))
            {
                if (!selection.Contains(source) && !selection.Contains(destination)) continue;
                AddEntityConnection(vertices, editor, source, destination);
            }
        }
    }

    private static void AddEntityConnection(List<SceneVertex> vertices, EditorScene editor,
        MapEntity source, MapEntity destination)
    {
        if (editor.Bounds(source) is not { } sourceBounds || editor.Bounds(destination) is not { } destinationBounds) return;
        Vector3 start = sourceBounds.Min / 2 + sourceBounds.Max / 2, end = destinationBounds.Min / 2 + destinationBounds.Max / 2;
        Vector3 direction = end - start;
        float length = direction.Length();
        if (!float.IsFinite(length) || length < 0.001f) return;
        direction /= length;
        Vector3 side = Vector3.Normalize(Vector3.Cross(direction, MathF.Abs(direction.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitY));
        float arrow = Math.Min(12, length * 0.2f);
        Vector3 color = new(0.35f, 0.9f, 0.7f);
        AddLine(vertices, start, end, color);
        AddLine(vertices, end, end - direction * arrow + side * arrow * 0.4f, color);
        AddLine(vertices, end, end - direction * arrow - side * arrow * 0.4f, color);
    }

    private static void AddVehiclePathPreview(List<SceneVertex> vertices, MapDocument document, MapEntity selectedEntity)
    {
        var preview = new VehiclePathPreview(document);
        if (preview.Find(selectedEntity) is not { } selected) return;
        HashSet<VehiclePathPreview.Node> connected = preview.ConnectedTo(selected);
        Vector3 pathColor = new(0.45f, 0.78f, 0.69f), cycleColor = new(0.91f, 0.66f, 0.36f),
            issueColor = new(0.92f, 0.47f, 0.45f), headingColor = new(0.71f, 0.63f, 0.92f);
        foreach (VehiclePathPreview.Node node in connected)
        {
            if (!node.HasPosition) continue;
            if (node.Next is { HasPosition: true } next && connected.Contains(next))
                AddArrow(node.Position, next.Position, node.Cycle && next.Cycle ? cycleColor : pathColor);
            if (node.Cycle) AddMarker(node.Position, 9, cycleColor);
            if (node.Warnings.Count > 0) AddMarker(node.Position, 13, issueColor);
        }
        if (!selected.HasPosition) return;
        if (selected.Heading is { } heading)
            AddArrow(selected.Position, selected.Position + heading * 40, headingColor);
        IReadOnlyList<(Vector3 Start, Vector3 End)> lookahead = preview.LookaheadSegments(selected);
        foreach (var segment in lookahead)
            for (int step = 0; step < 8; step += 2)
                AddLine(vertices, Vector3.Lerp(segment.Start, segment.End, step / 8f),
                    Vector3.Lerp(segment.Start, segment.End, (step + 1) / 8f), headingColor);
        if (lookahead.Count > 0) AddMarker(lookahead[^1].End, 5, headingColor);

        void AddMarker(Vector3 position, float radius, Vector3 color)
        {
            AddLine(vertices, position + new Vector3(-radius, -radius, 0), position + new Vector3(radius, radius, 0), color);
            AddLine(vertices, position + new Vector3(-radius, radius, 0), position + new Vector3(radius, -radius, 0), color);
        }

        void AddArrow(Vector3 start, Vector3 end, Vector3 color)
        {
            Vector3 difference = end - start;
            float length = difference.Length();
            if (!float.IsFinite(length) || length < 0.001f) return;
            Vector3 direction = difference / length;
            Vector3 side = Vector3.Normalize(Vector3.Cross(direction,
                MathF.Abs(direction.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitY));
            float arrow = Math.Min(12, length * 0.2f);
            AddLine(vertices, start, end, color);
            AddLine(vertices, end, end - direction * arrow + side * arrow * 0.4f, color);
            AddLine(vertices, end, end - direction * arrow - side * arrow * 0.4f, color);
        }
    }

}
