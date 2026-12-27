using System.Globalization;
using System.Numerics;
using IW4.Game.Assets.GameMap;
using IW4.Render;
using IW4.Render.EditorPreview;
using IW4.Render.Navigation;
using IW4.Render.Transforms;

namespace IW4.Studio.Desktop.Views;

internal static class NativeMapRenderCamera
{
    private const float FieldOfView = 55f * MathF.PI / 180f;
    private const float PreviewEyeHeight = 50f;
    private const float WalkingPitch = -0.035f;

    // Select the eye before material selection so fog and vision use the
    // same location as the first frame. Only the far plane needs scene bounds.
    internal static (RenderCamera? View, IReadOnlyList<RenderCamera> PlayerStarts) SelectMapView(
        string? mapIdentity, string? mapEntityString, IReadOnlyList<PathNode>? pathNodes,
        string? missionEntities)
    {
        var playerStarts = new List<RenderCamera>();
        if (missionEntities is not null)
        {
            // The base campaign route can be far outside the mission's playable area.
            ReadCameras(missionEntities, ending: false, mission: true, playerStarts);
            if (playerStarts.Count > 0)
                return (playerStarts[0], playerStarts);
        }

        bool ending = MapRenderEditorPreviewCreateArtFogResolver.TryGetMapName(
            mapIdentity, out string mapName, out _) && mapName == "ending";
        var (fixedView, start) = ReadCameras(mapEntityString, ending, mission: false, playerStarts);
        if (fixedView is not null || pathNodes is null)
            return (fixedView, playerStarts);
        return (pathNodes.Count > 0 ? SelectNavigationView(pathNodes, start) : start, playerStarts);
    }

    private static (RenderCamera? FixedView, RenderCamera? Start) ReadCameras(
        string? entities, bool ending, bool mission, List<RenderCamera> playerStarts)
    {
        RenderCamera? start = null;
        RenderCamera? fixedView = null;
        ReadOnlySpan<char> source = entities.AsSpan();
        int offset = 0;
        while (TryReadEntity(source, ref offset, out ReadOnlySpan<char> entity))
        {
            if (!TryReadCameraEntity(entity, ending, mission, out MapCameraKind kind, out Vector3 origin, out float yaw, out float pitch))
                continue;
            Vector3 position = RenderCoordinateConverter.GameToRenderPosition(origin);
            if (kind == MapCameraKind.Fixed)
            {
                fixedView ??= CreateCamera(position, yaw, pitch);
                continue;
            }

            playerStarts.Add(CreateCamera(position + Vector3.UnitY * MapWalkMovement.EyeHeight, yaw, pitch));
            if (kind == MapCameraKind.PlayerStart)
                start ??= CreateCamera(position + Vector3.UnitY * PreviewEyeHeight, yaw, pitch);
        }
        return (fixedView, start);
    }

    internal static RenderCamera CreateInitial(RenderBounds bounds, RenderCamera? mapView)
    {
        RenderCamera camera = mapView ?? CreateBoundsCamera(bounds);
        return camera with { FarPlane = MathF.Max(camera.FarPlane, camera.Position.Y + bounds.Radius * 4f) };
    }

    private static RenderCamera CreateCamera(Vector3 position, float yaw, float pitch) =>
        new(position, yaw, pitch, FieldOfView, 4f, 250000f);

    private static RenderCamera? SelectNavigationView(IReadOnlyList<PathNode> nodes, RenderCamera? start)
    {
        // A scripted player start can face a backdrop or sit outside the playable area.
        // Keep it when a local path link is in view. At a dead end the only
        // route leads back into the level. Otherwise choose a central route.
        Vector3 center = default;
        int count = 0;
        PathNode? nearest = null;
        float nearestDistanceSquared = float.PositiveInfinity;
        foreach (PathNode node in nodes)
        {
            if (!TryGetPathPosition(node, out Vector3 position))
                continue;
            center += position;
            count++;
            if (start is not { } camera)
                continue;
            float distance = Vector3.DistanceSquared(camera.Position, position);
            if (distance < nearestDistanceSquared)
            {
                nearest = node;
                nearestDistanceSquared = distance;
            }
        }
        if (count == 0)
            return start;

        center /= count;
        float bestDistanceInLinks = float.PositiveInfinity;
        RenderCamera? route = null;
        foreach (PathNode node in nodes)
        {
            if (!TryGetPathPosition(node, out Vector3 position))
                continue;
            float distance = Vector3.DistanceSquared(center, position);
            foreach (PathLink link in node.Constant.Links)
            {
                if (link.NodeNumber >= nodes.Count || link.DisconnectCount != 0 ||
                    !TryGetPathPosition(nodes[link.NodeNumber], out Vector3 target))
                    continue;
                Vector3 direction = target - position;
                direction.Y = 0;
                float lengthSquared = direction.LengthSquared();
                if (lengthSquared == 0)
                    continue;

                if (node == nearest && nearestDistanceSquared <= lengthSquared && start is { } camera)
                {
                    Vector3 toTarget = target - camera.Position;
                    if (Vector3.Dot(camera.Forward, toTarget) > toTarget.Length() * MathF.Cos(FieldOfView / 2))
                        return camera;
                    if (node.Constant.Links.Count == 1)
                        return FaceAlongPath(position, direction);
                }

                // Measure centrality in local link lengths to favor open
                // sightlines over tight corners at the navigation centroid.
                float distanceInLinks = distance / lengthSquared;
                if (distanceInLinks >= bestDistanceInLinks)
                    continue;
                bestDistanceInLinks = distanceInLinks;
                route = FaceAlongPath(position, direction);
            }
        }
        return route ?? start;
    }

    private static RenderCamera FaceAlongPath(Vector3 position, Vector3 direction) =>
        CreateCamera(position, MathF.Atan2(direction.X, -direction.Z), WalkingPitch);

    private static bool TryGetPathPosition(PathNode node, out Vector3 position)
    {
        position = default;
        PathNodeConstant point = node.Constant;
        if (point.NodeType != PathNodeType.PathNode ||
            (point.SpawnFlags & (PathNodeSpawnFlags.HasError | PathNodeSpawnFlags.DontLink)) != 0)
            return false;
        Vector3 origin = new(point.Origin.X, point.Origin.Y, point.Origin.Z);
        if (!float.IsFinite(origin.X) || !float.IsFinite(origin.Y) || !float.IsFinite(origin.Z))
            return false;
        position = RenderCoordinateConverter.GameToRenderPosition(origin) + Vector3.UnitY * PreviewEyeHeight;
        return true;
    }

    private static RenderCamera CreateBoundsCamera(RenderBounds bounds)
    {
        float radius = bounds.Radius;
        float targetHeight = bounds.IsValid
            ? bounds.Center.Y - radius * 0.001f
            : 0f;
        Vector3 target = new(
            radius * 0.04f,
            targetHeight,
            -radius * 0.074f);
        Vector3 position = target + new Vector3(
            -radius * 0.14f,
            radius * 0.02f,
            radius * 0.14f);
        Vector3 direction = Vector3.Normalize(target - position);
        return CreateCamera(
            position,
            MathF.Atan2(direction.X, -direction.Z),
            MathF.Asin(direction.Y));
    }

    private static bool TryReadEntity(
        ReadOnlySpan<char> source,
        ref int sourceOffset,
        out ReadOnlySpan<char> entity)
    {
        entity = default;
        int relativeStart = source[sourceOffset..].IndexOf('{');
        if (relativeStart < 0)
            return false;

        int entityStart = sourceOffset + relativeStart + 1;
        bool quoted = false;
        bool escaped = false;
        for (int index = entityStart; index < source.Length; index++)
        {
            char current = source[index];
            if (quoted)
            {
                if (escaped)
                    escaped = false;
                else if (current == '\\')
                    escaped = true;
                else if (current == '"')
                    quoted = false;
            }
            else if (current == '"')
            {
                quoted = true;
            }
            else if (current == '}')
            {
                entity = source[entityStart..index];
                sourceOffset = index + 1;
                return true;
            }
        }

        sourceOffset = source.Length;
        return false;
    }

    private static bool TryReadCameraEntity(
        ReadOnlySpan<char> entity,
        bool ending,
        bool mission,
        out MapCameraKind kind,
        out Vector3 origin,
        out float yaw,
        out float pitch)
    {
        kind = default;
        bool intermission = false;
        bool multiplayer = false;
        bool isStart = false;
        bool wakeup = false;
        origin = default;
        yaw = default;
        pitch = default;
        Vector3 angles = default;
        float singleAngle = 0f;
        bool hasOrigin = false;
        bool hasAngles = false;
        bool hasSingleAngle = false;
        int offset = 0;
        while (offset < entity.Length)
        {
            SkipWhitespace(entity, ref offset);
            if (offset == entity.Length)
                break;
            if (!TryReadQuotedToken(entity, ref offset, out ReadOnlySpan<char> key))
                return false;

            SkipWhitespace(entity, ref offset);
            if (!TryReadQuotedToken(entity, ref offset, out ReadOnlySpan<char> value))
                return false;

            if (key.Equals("classname", StringComparison.OrdinalIgnoreCase))
            {
                intermission = value.Equals("mp_global_intermission", StringComparison.OrdinalIgnoreCase);
                multiplayer = value.Equals("mp_dm_spawn", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("mp_tdm_spawn", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("mp_tdm_spawn_allies_start", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("mp_tdm_spawn_axis_start", StringComparison.OrdinalIgnoreCase);
                isStart = value.Equals("info_player_start", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("info_player_start_so", StringComparison.OrdinalIgnoreCase) ||
                    (mission && value.StartsWith("info_player_start_", StringComparison.OrdinalIgnoreCase));
            }
            else if (ending && key.Equals("targetname", StringComparison.OrdinalIgnoreCase))
                wakeup = value.Equals("end_scene_org", StringComparison.OrdinalIgnoreCase);
            else if (key.Equals("origin", StringComparison.OrdinalIgnoreCase))
                hasOrigin = TryParseVector3(value, out origin);
            else if (key.Equals("angles", StringComparison.OrdinalIgnoreCase))
                hasAngles = TryParseVector3(value, out angles);
            else if (key.Equals("angle", StringComparison.OrdinalIgnoreCase))
                hasSingleAngle = float.TryParse(value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out singleAngle) && float.IsFinite(singleAngle);
        }

        if (!hasOrigin)
            return false;

        // af_chase_knife_fight_code::get_anim_node places the wakeup rig
        // here. The ordinary player start is in the separate museum.
        if (wakeup)
            origin.Z += PreviewEyeHeight;
        if ((intermission || wakeup) && hasAngles)
            kind = MapCameraKind.Fixed;
        else if (multiplayer)
            kind = MapCameraKind.MultiplayerSpawn;
        else if (isStart)
            kind = MapCameraKind.PlayerStart;
        else
            return false;

        float gameYaw = hasAngles ? angles.Y : hasSingleAngle ? singleAngle : 0f;
        yaw = NormalizeDegrees(90f - gameYaw) * MathF.PI / 180f;
        pitch = kind == MapCameraKind.Fixed ? -NormalizeDegrees(angles.X) * MathF.PI / 180f : WalkingPitch;
        return true;
    }

    private static bool TryReadQuotedToken(
        ReadOnlySpan<char> source,
        ref int offset,
        out ReadOnlySpan<char> value)
    {
        value = default;
        if (offset >= source.Length || source[offset] != '"')
            return false;

        int valueStart = ++offset;
        bool escaped = false;
        while (offset < source.Length)
        {
            char current = source[offset];
            if (escaped)
            {
                escaped = false;
            }
            else if (current == '\\')
            {
                escaped = true;
            }
            else if (current == '"')
            {
                value = source[valueStart..offset];
                offset++;
                return true;
            }
            offset++;
        }

        return false;
    }

    private static bool TryParseVector3(
        ReadOnlySpan<char> source,
        out Vector3 value)
    {
        value = default;
        Span<float> components = stackalloc float[3];
        int offset = 0;
        for (int component = 0; component < components.Length; component++)
        {
            SkipWhitespace(source, ref offset);
            int start = offset;
            while (offset < source.Length && !char.IsWhiteSpace(source[offset]))
                offset++;
            if (start == offset ||
                !float.TryParse(
                    source[start..offset],
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out components[component]) ||
                !float.IsFinite(components[component]))
            {
                return false;
            }
        }

        SkipWhitespace(source, ref offset);
        if (offset != source.Length)
            return false;

        value = new Vector3(components[0], components[1], components[2]);
        return true;
    }

    private static void SkipWhitespace(ReadOnlySpan<char> source, ref int offset)
    {
        while (offset < source.Length && char.IsWhiteSpace(source[offset]))
            offset++;
    }

    private static float NormalizeDegrees(float degrees)
    {
        float normalized = degrees % 360f;
        if (normalized > 180f)
            return normalized - 360f;
        if (normalized <= -180f)
            return normalized + 360f;
        return normalized;
    }
}
