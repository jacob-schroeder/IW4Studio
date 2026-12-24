using System.Runtime.InteropServices;
using IW4.Render.EditorPreview;
using Group = IW4.Render.EditorPreview.MapRenderEditorDrawGroup<IW4.Render.WebGpu.XModel.PreviewPass>;

namespace IW4.Render.WebGpu.XModel;

internal sealed class FxPreviewBatches
{
    private readonly Dictionary<string, (Group Group, bool NeedsTangent, bool InstancesModels)> _materials = new(StringComparer.Ordinal);
    private readonly List<Group> _queue = [];
    private readonly List<Group> _translucent = [];
    private readonly List<string> _diagnostics = [];
    private readonly FxTriangleFilter _filter = new();

    internal IReadOnlyList<Group> Queue => _queue;
    internal IReadOnlyList<string> Diagnostics => _diagnostics.ToArray();
    internal bool UseCheckerboard { get; }

    internal FxPreviewBatches(XModelRenderLod lod, Group[] groups)
    {
        // A distortion-only preview needs detail in the resolved scene to refract.
        UseCheckerboard = groups.Length > 0 &&
            groups.All(group => group.AuthoredPasses.All(pass => pass.SamplesPostSun));
        foreach (Group group in groups)
        {
            string name = lod.Surfaces[(int)group.SourceOrdinal].MaterialName;
            _materials.TryAdd(name, (group, group.AuthoredPasses.Any(pass => pass.NeedsTangent),
                group.AuthoredPasses.All(pass => pass.InstancesModels)));
        }
    }

    internal void Update(Dictionary<string, FxDrawBatch> samples, RenderCamera camera)
    {
        _diagnostics.Clear();
        _queue.Clear();
        _translucent.Clear();
        foreach (var (name, batch) in samples)
        {
            if (batch.IsEmpty || !_materials.TryGetValue(name, out var material)) continue;
            if (!material.InstancesModels || batch.Vertices.Count > 0) batch.ExpandModels();
            ReadOnlySpan<FxPreviewVertex> vertices = CollectionsMarshal.AsSpan(batch.Vertices);
            if (vertices.Length % 3 != 0)
            {
                _diagnostics.Add($"{name}: incomplete FX triangle list");
                continue;
            }
            var drawable = material.NeedsTangent ? _filter.WithTangents(vertices) : vertices;
            if (drawable.Length != vertices.Length)
                _diagnostics.Add($"{name}: skipped {(vertices.Length - drawable.Length) / 3} FX triangle(s) without authored tangent data");
            if (drawable.IsEmpty && batch.Clouds.Count == 0 && batch.Models.Count == 0)
                continue;
            var group = material.Group;
            if (!group.AuthoredPasses[0].Surface.UpdateFx(drawable, batch, camera, out string blocker))
            {
                _diagnostics.Add($"{name}: {blocker}");
                continue;
            }
            (group.Bucket == MapRenderEditorDrawBucket.Translucent ? _translucent : _queue).Add(group);
        }
        _queue.AddRange(_translucent);
    }
}
