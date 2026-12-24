using System.Globalization;
using System.Numerics;
using IW4.Game.Assets.RawFile;
using IW4.Render.Assets;
using IW4.Render.Execution.Fog;

namespace IW4.Render.EditorPreview;

/// <summary>
/// Resolves the map startup fog into the active GfxFog shape consumed by R_SetFrameFog.
/// </summary>
internal static partial class MapRenderEditorPreviewCreateArtFogResolver
{
    private const int MaximumScriptByteCount = 4 * 1024 * 1024;
    private const int BasicFogArgumentCount = 7;
    private const int SunFogArgumentCount = 14;
    // Retain the captured single-precision createart density conversion.
    private const float HalfTransmissionNaturalLog = 0.6931471f;

    internal static MapRenderEditorPreviewCreateArtFogResolution Resolve(
        string? mapIdentity,
        long expectedPoolRevision,
        IMapRenderCanonicalRawFileProvider provider,
        MapRenderCampaignView view)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (expectedPoolRevision < 0)
            throw new ArgumentOutOfRangeException(nameof(expectedPoolRevision));

        if (!TryGetMapName(mapIdentity, out string mapName, out string detail))
            return Failed(MapRenderEditorPreviewCreateArtFogStatus.InvalidMapIdentity, detail);

        var art = ResolveScript($"maps/createart/{mapName}_art.gsc", expectedPoolRevision, provider);
        if (art.Status is not (MapRenderEditorPreviewCreateArtFogStatus.CanonicalRawFileAbsent or
            MapRenderEditorPreviewCreateArtFogStatus.SetExpFogMissing))
            return art;

        if (!mapName.StartsWith("mp_", StringComparison.Ordinal))
        {
            var campaign = ResolveCampaign(mapName, expectedPoolRevision, provider, view);
            // Keep a missing mission dependency distinct from an optional MP preset.
            return campaign.Status == MapRenderEditorPreviewCreateArtFogStatus.CanonicalRawFileAbsent
                ? Failed(MapRenderEditorPreviewCreateArtFogStatus.SetExpFogMissing, campaign.Detail)
                : campaign;
        }

        var startup = ResolveScript($"maps/mp/{mapName}.gsc", expectedPoolRevision, provider);
        return startup.Status is MapRenderEditorPreviewCreateArtFogStatus.CanonicalRawFileAbsent or
            MapRenderEditorPreviewCreateArtFogStatus.SetExpFogMissing ? art : startup;
    }

    private static MapRenderEditorPreviewCreateArtFogResolution? ReadScript(
        string canonicalName, long expectedPoolRevision, IMapRenderCanonicalRawFileProvider provider,
        out string masked)
    {
        masked = string.Empty;
        if (!provider.HasCanonicalAssetPoolRevision(expectedPoolRevision))
        {
            return Failed(
                MapRenderEditorPreviewCreateArtFogStatus
                    .AssetPoolRevisionMismatch,
                $"The active RawFile provider no longer owns pool revision {expectedPoolRevision}.");
        }

        bool rawFileResolved = provider.TryResolveCanonicalRawFile(
            canonicalName,
            expectedPoolRevision,
            out RawFileAsset? rawFile);
        // The provider boundary is intentionally checked on both sides of the
        // lookup. A canonical-pool replacement during lookup must not be
        // misclassified as an absent createart file and authorize neutral fog.
        if (!provider.HasCanonicalAssetPoolRevision(expectedPoolRevision))
        {
            return Failed(
                MapRenderEditorPreviewCreateArtFogStatus
                    .AssetPoolRevisionMismatch,
                $"The active RawFile provider changed while resolving '{canonicalName}' at pool revision {expectedPoolRevision}.");
        }

        if (!rawFileResolved)
        {
            return Failed(
                MapRenderEditorPreviewCreateArtFogStatus
                    .CanonicalRawFileAbsent,
                $"Canonical script RawFile '{canonicalName}' is absent at pool revision {expectedPoolRevision}.");
        }
        if (rawFile is null)
        {
            return Failed(
                MapRenderEditorPreviewCreateArtFogStatus
                    .RawFileMetadataInvalid,
                $"Canonical script RawFile provider returned a successful lookup with no asset for '{canonicalName}'.");
        }

        if (!MapRenderCanonicalRawFileTextDecoder.TryDecode(
                rawFile,
                MaximumScriptByteCount,
                out string script,
                out MapRenderCanonicalRawFileTextDecodeStatus decodeStatus,
                out string decodeDetail))
        {
            return Failed(
                decodeStatus switch
                {
                    MapRenderCanonicalRawFileTextDecodeStatus.BufferMissing =>
                        MapRenderEditorPreviewCreateArtFogStatus
                            .RawFileBufferMissing,
                    MapRenderCanonicalRawFileTextDecodeStatus.DecodeFailed =>
                        MapRenderEditorPreviewCreateArtFogStatus
                            .RawFileDecodeFailed,
                    _ => MapRenderEditorPreviewCreateArtFogStatus
                        .RawFileMetadataInvalid
                },
                $"Canonical script RawFile '{canonicalName}' is unusable: {decodeDetail}");
        }

        if (!MapRenderCreateArtLexer.TryMaskComments(script, out masked, out var failure))
            return Failed(MapRenderEditorPreviewCreateArtFogStatus.SetExpFogMalformed,
                $"Invalid fog script '{canonicalName}' ({failure}).");

        return null;
    }

    private static MapRenderEditorPreviewCreateArtFogResolution ResolveScript(
        string canonicalName, long expectedPoolRevision, IMapRenderCanonicalRawFileProvider provider)
    {
        if (ReadScript(canonicalName, expectedPoolRevision, provider, out string masked) is { } failure)
            return failure;

        return ResolveCommands(canonicalName, MapRenderCreateArtLexer.FindFunctionBody(masked, "main") ?? masked);
    }

    private static MapRenderEditorPreviewCreateArtFogResolution ResolveCommands(
        string canonicalName, string startup)
    {
        if (!MapRenderCreateArtLexer.TryReadCalls(startup, "setExpFog", out List<string> calls))
            return Failed(MapRenderEditorPreviewCreateArtFogStatus.SetExpFogMalformed,
                $"Invalid setExpFog argument list in '{canonicalName}'.");

        string? visionName = null;
        string[] fields;
        if (calls.Count > 1)
            return Failed(MapRenderEditorPreviewCreateArtFogStatus.SetExpFogAmbiguous,
                $"Found {calls.Count} setExpFog calls in '{canonicalName}'.");
        if (calls.Count == 1)
        {
            if (!MapRenderCreateArtLexer.TrySplitTopLevel(calls[0], out fields, out string detail))
                return Failed(MapRenderEditorPreviewCreateArtFogStatus.SetExpFogMalformed, detail);
        }
        else if (!MapRenderNamedFog.TryRead(startup, startup, out fields, out visionName))
            return MissingFog(canonicalName);

        return CreateFog(canonicalName, fields, visionName);
    }

    private static MapRenderEditorPreviewCreateArtFogResolution CreateFog(
        string canonicalName, string[] fields, string? visionName)
    {
        if (!TryCreateActiveFog(
                fields,
                out MapRenderActiveFogState? activeFog,
                out MapRenderEditorPreviewCreateArtFogStatus valueStatus,
                out string valueDetail))
        {
            return Failed(
                valueStatus,
                $"Canonical script RawFile '{canonicalName}' has an invalid setExpFog call: {valueDetail}");
        }

        return new MapRenderEditorPreviewCreateArtFogResolution(
            MapRenderEditorPreviewCreateArtFogStatus.Ready,
            activeFog,
            $"Canonical script RawFile '{canonicalName}' supplied the active Live Preview fog state.")
        {
            VisionName = visionName,
            ScriptName = canonicalName
        };
    }

    private static MapRenderEditorPreviewCreateArtFogResolution MissingFog(string name) =>
        Failed(MapRenderEditorPreviewCreateArtFogStatus.SetExpFogMissing,
            $"No unique startup fog was found in '{name}'.");

    internal static bool TryGetMapName(
        string? mapIdentity,
        out string canonicalName,
        out string detail)
    {
        canonicalName = string.Empty;
        detail = string.Empty;
        if (string.IsNullOrWhiteSpace(mapIdentity))
        {
            detail = "A map identity is required for canonical createart lookup.";
            return false;
        }

        string normalized = mapIdentity
            .Trim()
            .Replace('\\', '/');
        string mapName = normalized.Split(
                '/',
                StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault() ?? string.Empty;
        int extension = mapName.LastIndexOf('.');
        if (extension > 0)
            mapName = mapName[..extension];
        if (mapName.Length == 0 || mapName.Any(character =>
                !char.IsAsciiLetterOrDigit(character) &&
                character != '_' &&
                character != '-'))
        {
            detail = $"Map identity '{mapIdentity}' does not contain a safe canonical map name.";
            return false;
        }

        canonicalName = mapName.ToLowerInvariant();
        return true;
    }

    private static bool TryCreateActiveFog(
        string[] fields,
        out MapRenderActiveFogState? activeFog,
        out MapRenderEditorPreviewCreateArtFogStatus status,
        out string detail)
    {
        activeFog = null;
        status = MapRenderEditorPreviewCreateArtFogStatus.SetExpFogMalformed;
        detail = string.Empty;
        // TU1.14 0x1A0DC8 emits the base seven fields and a sun-fog
        // flag. The extended form also reads a direction vector at index 10.
        if (fields.Length is not (BasicFogArgumentCount or SunFogArgumentCount))
        {
            detail = $"Expected 7 or 14 setExpFog arguments, found {fields.Length}.";
            return false;
        }

        bool sunEnabled = fields.Length == SunFogArgumentCount;
        float[] scalar = new float[SunFogArgumentCount - 1];
        int scalarIndex = 0;
        for (int fieldIndex = 0; fieldIndex < fields.Length; fieldIndex++)
        {
            if (fieldIndex == 10)
                continue;
            if (!float.TryParse(
                    fields[fieldIndex],
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out float value) ||
                !float.IsFinite(value))
            {
                detail = $"Argument {fieldIndex} is not a finite float.";
                return false;
            }

            scalar[scalarIndex++] = value;
        }

        Vector3 direction = default;
        if (sunEnabled && !TryParseDirection(fields[10], out direction, out detail))
            return false;

        float fogStart = scalar[0];
        float halfDistance = scalar[1];
        float fogRed = scalar[2];
        float fogGreen = scalar[3];
        float fogBlue = scalar[4];
        float fogMaxOpacity = scalar[5];
        float transitionSeconds = scalar[6];
        float sunRed = scalar[7];
        float sunGreen = scalar[8];
        float sunBlue = scalar[9];
        float beginAngle = scalar[10];
        float endAngle = scalar[11];
        float sunFogScale = scalar[12];

        float directionLengthSquared = direction.LengthSquared();
        if (fogStart < 0f || halfDistance <= 0f ||
            transitionSeconds < 0f ||
            !Unit(fogRed) || !Unit(fogGreen) || !Unit(fogBlue) ||
            !Unit(fogMaxOpacity) ||
            !Unit(sunRed) || !Unit(sunGreen) || !Unit(sunBlue) ||
            beginAngle < 0f || beginAngle > 180f ||
            endAngle < 0f || endAngle > 180f ||
            (sunEnabled && beginAngle >= endAngle) ||
            sunFogScale < 0f ||
            !float.IsFinite(directionLengthSquared) ||
            (sunEnabled && directionLengthSquared <= 0.00000001f))
        {
            status = MapRenderEditorPreviewCreateArtFogStatus
                .SetExpFogValueOutOfRange;
            detail = "One or more setExpFog values are outside the supported GfxFog domain.";
            return false;
        }
        // A static preview shows the settled target of a timed transition.
        float density = HalfTransmissionNaturalLog / halfDistance;
        if (!float.IsFinite(density) || density <= 0f)
        {
            status = MapRenderEditorPreviewCreateArtFogStatus
                .SetExpFogValueOutOfRange;
            detail = "Fog half-distance did not produce a finite positive density.";
            return false;
        }
        float fogDistanceTerm = density * fogStart;
        float sunDensityTerm = density * sunFogScale;
        if (!float.IsFinite(fogDistanceTerm) ||
            !float.IsFinite(sunDensityTerm))
        {
            status = MapRenderEditorPreviewCreateArtFogStatus
                .SetExpFogValueOutOfRange;
            detail =
                "Fog density produced a nonfinite distance or sun-scale row term.";
            return false;
        }

        var fogColor = new MapRenderBgra8Color(
            ToByte(fogBlue),
            ToByte(fogGreen),
            ToByte(fogRed),
            byte.MaxValue);
        var sunColor = new MapRenderBgra8Color(
            ToByte(sunBlue),
            ToByte(sunGreen),
            ToByte(sunRed),
            byte.MaxValue);
        activeFog = new MapRenderActiveFogState(
            startTime: 0,
            finishTime: 0,
            fogColor,
            fogStart,
            density,
            fogMaxOpacity,
            new MapRenderActiveSunFogState(
                sunEnabled,
                sunColor,
                direction,
                beginAngle,
                endAngle,
                sunFogScale));
        return true;
    }

    private static bool TryParseDirection(
        string field,
        out Vector3 direction,
        out string detail)
    {
        direction = default;
        detail = string.Empty;
        string trimmed = field.Trim();
        if (trimmed.Length < 5 || trimmed[0] != '(' || trimmed[^1] != ')')
        {
            detail = "Sun-fog direction is not a parenthesized vector.";
            return false;
        }

        if (!MapRenderCreateArtLexer.TrySplitTopLevel(
                trimmed[1..^1],
                out string[] components,
                out detail) ||
            components.Length != 3)
        {
            if (detail.Length == 0)
                detail = "Sun-fog direction must contain three components.";
            return false;
        }

        float[] values = new float[3];
        for (int index = 0; index < values.Length; index++)
        {
            if (!float.TryParse(
                    components[index],
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out values[index]) ||
                !float.IsFinite(values[index]))
            {
                detail = $"Sun-fog direction component {index} is not finite.";
                return false;
            }
        }

        direction = new(values[0], values[1], values[2]);
        return true;
    }

    private static bool Unit(float value) => value is >= 0f and <= 1f;

    private static byte ToByte(float value) => checked((byte)Math.Clamp(
        (int)MathF.Round(value * byte.MaxValue),
        byte.MinValue,
        byte.MaxValue));

    private static MapRenderEditorPreviewCreateArtFogResolution Failed(
        MapRenderEditorPreviewCreateArtFogStatus status,
        string detail) =>
        new(status, null, detail);
}
