using System.Collections.ObjectModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using IW4.Render.Transforms;

namespace IW4.Render.EditorPreview;

/// <summary>
/// Pure host-preview queue ordering. Opaque and cutout groups use an optional
/// cached state/material key and otherwise retain source order; translucent
/// groups use back-to-front view depth and stable source ordinal ties. The
/// original group objects are returned, so authored pass sequences remain
/// contiguous.
/// </summary>
internal static class MapRenderEditorDrawQueueSorter
{
    /// <summary>
    /// Allocation-free moving-camera path for a renderer-owned immutable
    /// group array. The returned view is frame-local and is overwritten by a
    /// later call for the same array identity.
    /// </summary>
    internal static IReadOnlyList<MapRenderEditorDrawGroup<TPass>>
        SortImmutableFrame<TPass>(
            MapRenderEditorDrawGroup<TPass>[] groups,
            Vector3 cameraPosition,
            Vector3 cameraForward)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ValidateCamera(cameraPosition, cameraForward);
        QueueCache<TPass> cache = CacheStore<TPass>.ByGroupList.GetValue(
            groups,
            static _ => new QueueCache<TPass>());
        return cache.SortImmutableFrame(
            groups,
            cameraPosition,
            cameraForward);
    }

    private static void ValidateCamera(
        Vector3 cameraPosition,
        Vector3 cameraForward)
    {
        if (!RenderNumerics.IsFinite(cameraPosition))
            throw new ArgumentOutOfRangeException(nameof(cameraPosition));

        float forwardLengthSquared = cameraForward.LengthSquared();
        if (!RenderNumerics.IsFinite(cameraForward) ||
            !float.IsFinite(forwardLengthSquared) ||
            forwardLengthSquared <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(cameraForward));
        }
    }

    private static int Compare<TPass>(
        QueueEntry<TPass> left,
        QueueEntry<TPass> right)
    {
        int comparison = ((int)left.Group.Bucket).CompareTo(
            (int)right.Group.Bucket);
        if (comparison != 0)
            return comparison;

        if (left.Group.Bucket == MapRenderEditorDrawBucket.Translucent)
        {
            comparison = right.Depth.CompareTo(left.Depth);
            if (comparison != 0)
                return comparison;
        }
        else
        {
            comparison = Nullable.Compare(
                left.Group.CameraIndependentSortKey,
                right.Group.CameraIndependentSortKey);
            if (comparison != 0)
                return comparison;
        }

        comparison = left.Group.SourceOrdinal.CompareTo(right.Group.SourceOrdinal);
        return comparison != 0
            ? comparison
            : left.InputOrdinal.CompareTo(right.InputOrdinal);
    }

    private static class CacheStore<TPass>
    {
        internal static ConditionalWeakTable<object, QueueCache<TPass>>
            ByGroupList
        { get; } = new();
    }

    private sealed class QueueCache<TPass>
    {
        private readonly object _gate = new();
        private MapRenderEditorDrawGroup<TPass>[] _cameraIndependent = [];
        private QueueEntry<TPass>[] _translucentTemplates = [];
        private QueueEntry<TPass>[] _translucentScratch = [];
        private ReadOnlyCollection<MapRenderEditorDrawGroup<TPass>>?
            _cameraIndependentResult;
        private MapRenderEditorDrawGroup<TPass>[] _frameResult = [];
        private ReadOnlyCollection<MapRenderEditorDrawGroup<TPass>>?
            _frameResultView;
        private CameraSortKey? _lastFrameCamera;
        private bool _initialized;

        internal IReadOnlyList<MapRenderEditorDrawGroup<TPass>>
            SortImmutableFrame(
                MapRenderEditorDrawGroup<TPass>[] groups,
                Vector3 cameraPosition,
                Vector3 cameraForward)
        {
            lock (_gate)
            {
                if (!_initialized)
                    Rebuild(groups);
                if (_translucentTemplates.Length == 0)
                    return _cameraIndependentResult!;

                var camera = new CameraSortKey(
                    cameraPosition,
                    cameraForward);
                if (_lastFrameCamera == camera &&
                    _frameResultView is not null)
                {
                    return _frameResultView;
                }

                ResolveAndSortTranslucent(
                    groups,
                    cameraPosition,
                    cameraForward);
                for (int index = 0;
                     index < _translucentScratch.Length;
                     index++)
                {
                    _frameResult[_cameraIndependent.Length + index] =
                        _translucentScratch[index].Group;
                }
                _lastFrameCamera = camera;
                return _frameResultView!;
            }
        }

        private void ResolveAndSortTranslucent(
            IReadOnlyList<MapRenderEditorDrawGroup<TPass>> groups,
            Vector3 cameraPosition,
            Vector3 cameraForward)
        {
            for (int index = 0;
                 index < _translucentTemplates.Length;
                 index++)
            {
                QueueEntry<TPass> template =
                    _translucentTemplates[index];
                float depth = template.Group.ResolveDepth(
                    cameraPosition,
                    cameraForward);
                if (!float.IsFinite(depth))
                {
                    throw new ArgumentException(
                        $"Editor draw group {template.InputOrdinal} produced a non-finite sort depth.",
                        nameof(groups));
                }
                _translucentScratch[index] = template with
                {
                    Depth = depth
                };
            }
            Array.Sort(
                _translucentScratch,
                QueueEntryComparison<TPass>.Instance);
        }

        private void Rebuild(
            IReadOnlyList<MapRenderEditorDrawGroup<TPass>> groups)
        {
            int cameraIndependentCount = 0;
            int translucentCount = 0;
            for (int inputOrdinal = 0;
                 inputOrdinal < groups.Count;
                 inputOrdinal++)
            {
                MapRenderEditorDrawGroup<TPass> group = groups[inputOrdinal]
                    ?? throw new ArgumentException(
                        $"Editor draw group {inputOrdinal} is null.",
                        nameof(groups));
                if (group.Bucket ==
                    MapRenderEditorDrawBucket.Translucent)
                {
                    translucentCount++;
                }
                else
                {
                    cameraIndependentCount++;
                }
            }

            var cameraIndependentEntries = new QueueEntry<TPass>[
                cameraIndependentCount];
            var translucentTemplates = new QueueEntry<TPass>[
                translucentCount];
            int cameraIndependentIndex = 0;
            int translucentIndex = 0;
            for (int inputOrdinal = 0; inputOrdinal < groups.Count; inputOrdinal++)
            {
                MapRenderEditorDrawGroup<TPass> group = groups[inputOrdinal];
                var queueEntry = new QueueEntry<TPass>(
                    group,
                    inputOrdinal,
                    Depth: 0f);
                if (group.Bucket ==
                    MapRenderEditorDrawBucket.Translucent)
                {
                    translucentTemplates[translucentIndex++] = queueEntry;
                }
                else
                {
                    cameraIndependentEntries[cameraIndependentIndex++] =
                        queueEntry;
                }
            }

            Array.Sort(
                cameraIndependentEntries,
                QueueEntryComparison<TPass>.Instance);
            var cameraIndependent =
                new MapRenderEditorDrawGroup<TPass>[
                    cameraIndependentEntries.Length];
            for (int index = 0;
                 index < cameraIndependentEntries.Length;
                 index++)
            {
                cameraIndependent[index] =
                    cameraIndependentEntries[index].Group;
            }

            _cameraIndependent = cameraIndependent;
            _translucentTemplates = translucentTemplates;
            _translucentScratch = new QueueEntry<TPass>[translucentCount];
            _cameraIndependentResult = translucentCount == 0
                ? Array.AsReadOnly(cameraIndependent)
                : null;
            _frameResult = new MapRenderEditorDrawGroup<TPass>[
                groups.Count];
            cameraIndependent.CopyTo(_frameResult, 0);
            _frameResultView = Array.AsReadOnly(_frameResult);
            _lastFrameCamera = null;
            _initialized = true;
        }
    }

    private static class QueueEntryComparison<TPass>
    {
        internal static Comparison<QueueEntry<TPass>> Instance { get; } =
            MapRenderEditorDrawQueueSorter.Compare;
    }

    private readonly record struct CameraSortKey(
        Vector3 Position,
        Vector3 Forward);

    private readonly record struct QueueEntry<TPass>(
        MapRenderEditorDrawGroup<TPass> Group,
        int InputOrdinal,
        float Depth);
}
