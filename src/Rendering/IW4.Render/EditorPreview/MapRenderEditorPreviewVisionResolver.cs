using System.Globalization;
using System.Numerics;
using IW4.Game.Assets.RawFile;
using IW4.Render.Assets;

namespace IW4.Render.EditorPreview;

/// <summary>
/// Resolves the map's immediate createart vision, MP startup map vision, or
/// native base vision and parses the renderer-owned subset of its RawFile.
/// </summary>
public static class MapRenderEditorPreviewVisionResolver
{
    private const int MaximumTextByteCount = 4 * 1024 * 1024;
    private const float MaximumStrength = 16f;
    private const float MaximumTint = 16f;
    private const float MaximumGlowRadius = 1024f;

    internal static MapRenderEditorPreviewVisionResolution Resolve(
        string? mapIdentity,
        long expectedPoolRevision,
        IMapRenderCanonicalRawFileProvider provider,
        string? startupVisionName,
        MapRenderCampaignView view)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (expectedPoolRevision < 0)
            throw new ArgumentOutOfRangeException(nameof(expectedPoolRevision));

        if (!MapRenderEditorPreviewCreateArtFogResolver.TryGetMapName(
                mapIdentity, out string mapName, out string mapDetail))
            return Failed(MapRenderEditorPreviewVisionStatus.InvalidMapIdentity, mapDetail);

        string createArtName = $"maps/createart/{mapName}_art.gsc";
        if (!provider.HasCanonicalAssetPoolRevision(expectedPoolRevision))
        {
            return Failed(
                MapRenderEditorPreviewVisionStatus
                    .AssetPoolRevisionMismatch,
                $"The active RawFile provider no longer owns pool revision {expectedPoolRevision}.");
        }

        bool createArtResolved = provider.TryResolveCanonicalRawFile(
                createArtName,
                expectedPoolRevision,
                out RawFileAsset? createArt);
        if (!provider.HasCanonicalAssetPoolRevision(expectedPoolRevision))
        {
            return Failed(
                MapRenderEditorPreviewVisionStatus.AssetPoolRevisionMismatch,
                $"The active RawFile provider changed while resolving '{createArtName}'.");
        }
        if (createArtResolved && createArt is null)
        {
            return Failed(
                MapRenderEditorPreviewVisionStatus.CreateArtRawFileInvalid,
                $"Canonical createart RawFile provider returned a successful lookup with no asset for '{createArtName}'.");
        }

        // maps/mp/_load.gsc selects the map name at zero time. The native
        // base slot starts at "default" (SP 0x536A0, MP TU1.14 0x87438).
        bool multiplayer = mapName.StartsWith("mp_", StringComparison.Ordinal);
        string visionName = startupVisionName ?? (multiplayer ? mapName : "default");
        string sourceDetail = startupVisionName is not null
            ? "The campaign startup script selected the vision."
            : multiplayer ? "MP startup selected the map name." : "Using the initial base vision.";
        if (createArt is not null)
        {
            if (!TryDecode(createArt, out string script, out string decodeDetail))
                return Failed(MapRenderEditorPreviewVisionStatus.CreateArtRawFileInvalid,
                    $"Cannot decode '{createArtName}' - {decodeDetail}");

            if (TryFindImmediateVisionCall(script, out string selected, out float transitionSeconds,
                    out MapRenderEditorPreviewVisionStatus status, out string detail))
            {
                if (transitionSeconds != 0f)
                    return Failed(MapRenderEditorPreviewVisionStatus.VisionSetTransitionUnsupported,
                        $"Vision '{selected}' requires a timed transition.");
                visionName = selected;
                sourceDetail = $"Selected by '{createArtName}'.";
            }
            else if (status != MapRenderEditorPreviewVisionStatus.VisionSetCallMissing)
            {
                return Failed(status, detail);
            }
        }

        if (!multiplayer && createArt is null && startupVisionName is null)
        {
            try
            {
                if (view.FindVision() is { } spawnVision)
                {
                    visionName = spawnVision;
                    sourceDetail = "Selected by the vision trigger containing the opening camera.";
                }
            }
            catch (InvalidDataException error)
            {
                return Failed(MapRenderEditorPreviewVisionStatus.VisionSetCallMalformed, error.Message);
            }
        }

        // SP 0x531F4 and MP TU1.14 0x86A68 retry default only on a missing file. Invalid
        // contents or a revision change must not silently change the profile.
        string visionRawFileName;
        RawFileAsset? visionRawFile;
        while (true)
        {
            visionRawFileName = $"vision/{visionName}.vision";
            bool found = provider.TryResolveCanonicalRawFile(
                visionRawFileName, expectedPoolRevision, out visionRawFile);
            if (!provider.HasCanonicalAssetPoolRevision(expectedPoolRevision))
                return Failed(MapRenderEditorPreviewVisionStatus.AssetPoolRevisionMismatch,
                    $"The active RawFile provider changed while resolving '{visionRawFileName}'.");
            if (found)
            {
                if (visionRawFile is null)
                    return Failed(MapRenderEditorPreviewVisionStatus.VisionRawFileInvalid,
                        $"The provider returned no asset for '{visionRawFileName}'.");
                break;
            }
            if (visionName == "default")
                return Failed(MapRenderEditorPreviewVisionStatus.VisionRawFileAbsent,
                    $"Base vision '{visionRawFileName}' is absent at pool revision {expectedPoolRevision}.");
            sourceDetail += $" Missing '{visionRawFileName}', using the native base vision.";
            visionName = "default";
        }

        if (!TryDecode(
                visionRawFile,
                out string visionText,
                out string visionDecodeDetail))
        {
            return Failed(
                MapRenderEditorPreviewVisionStatus.VisionRawFileInvalid,
                $"Canonical vision RawFile '{visionRawFileName}' is unusable: {visionDecodeDetail}");
        }

        if (!TryParseVision(
                visionName,
                visionText,
                out MapRenderEditorPreviewVisionState? vision,
                out MapRenderEditorPreviewVisionStatus visionStatus,
                out string visionDetail))
        {
            return Failed(
                visionStatus,
                $"Canonical vision RawFile '{visionRawFileName}' is unusable: {visionDetail}");
        }

        return new MapRenderEditorPreviewVisionResolution(
            MapRenderEditorPreviewVisionStatus.Ready,
            vision,
            $"{sourceDetail} Resolved canonical vision RawFile '{visionRawFileName}'.");
    }

    private static bool TryDecode(
        RawFileAsset rawFile,
        out string text,
        out string detail)
    {
        return MapRenderCanonicalRawFileTextDecoder.TryDecode(
            rawFile,
            MaximumTextByteCount,
            out text,
            out _,
            out detail);
    }

    private static bool TryFindImmediateVisionCall(
        string createArt,
        out string visionName,
        out float transitionSeconds,
        out MapRenderEditorPreviewVisionStatus status,
        out string detail)
    {
        visionName = string.Empty;
        transitionSeconds = 0f;
        status = MapRenderEditorPreviewVisionStatus.VisionSetCallMissing;
        detail = string.Empty;
        if (!MapRenderCreateArtLexer.TryMaskComments(
                createArt,
                out string searchable,
                out MapRenderCreateArtLexicalFailure lexicalFailure))
        {
            status = MapRenderEditorPreviewVisionStatus
                .VisionSetCallMalformed;
            detail = lexicalFailure switch
            {
                MapRenderCreateArtLexicalFailure.UnterminatedQuotedString =>
                    "Createart contains an unterminated quoted string.",
                MapRenderCreateArtLexicalFailure.UnterminatedBlockComment =>
                    "Createart contains an unterminated block comment.",
                _ => string.Empty
            };
            return false;
        }

        if (!MapRenderCreateArtLexer.TryReadCalls(searchable, IsVisionCall, out List<string> calls))
        {
            status = MapRenderEditorPreviewVisionStatus.VisionSetCallMalformed;
            detail = "Vision selection has an invalid argument list.";
            return false;
        }

        if (calls.Count == 0)
        {
            detail = "No immediate VisionSetNaked or maps\\_utility::set_vision_set call was found.";
            return false;
        }
        if (calls.Count != 1)
        {
            status = MapRenderEditorPreviewVisionStatus
                .VisionSetCallAmbiguous;
            detail =
                $"Expected one immediate vision selection call, found {calls.Count}.";
            return false;
        }

        if (!MapRenderCreateArtLexer.TrySplitTopLevel(calls[0], out string[] fields, out _) ||
            fields.Length != 2)
        {
            status = MapRenderEditorPreviewVisionStatus
                .VisionSetCallMalformed;
            detail = "Vision selection must have exactly a quoted name and transition duration.";
            return false;
        }

        if (!MapRenderCreateArtLexer.TryReadName(fields[0], out string selected))
        {
            status = MapRenderEditorPreviewVisionStatus.VisionSetCallMalformed;
            detail = "Vision selection requires a quoted canonical vision name.";
            return false;
        }
        if (!float.TryParse(
                fields[1],
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out transitionSeconds) ||
            !float.IsFinite(transitionSeconds) ||
            transitionSeconds < 0f)
        {
            status = MapRenderEditorPreviewVisionStatus
                .VisionSetCallMalformed;
            detail = "Vision selection transition is not a finite nonnegative number.";
            return false;
        }

        visionName = selected;
        return true;
    }

    private static bool IsVisionCall(string script, int start, int length)
    {
        ReadOnlySpan<char> name = script.AsSpan(start, length);
        return name.Equals("VisionSetNaked", StringComparison.OrdinalIgnoreCase) ||
            ((name.Equals("set_vision_set", StringComparison.OrdinalIgnoreCase) ||
              name.Equals("vision_set_changes", StringComparison.OrdinalIgnoreCase)) &&
             MapRenderCreateArtLexer.HasUtilityQualifier(script, start));
    }

    private static bool TryParseVision(
        string name,
        string text,
        out MapRenderEditorPreviewVisionState? vision,
        out MapRenderEditorPreviewVisionStatus status,
        out string detail)
    {
        vision = null;
        status = MapRenderEditorPreviewVisionStatus.VisionFieldMalformed;
        detail = string.Empty;
        var fields = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);
        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');
        for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            string line = lines[lineIndex].Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                continue;
            int whitespace = line.IndexOfAny([' ', '\t']);
            if (whitespace <= 0)
            {
                detail = $"Line {lineIndex + 1} has no quoted value.";
                return false;
            }
            string key = line[..whitespace];
            string value = line[whitespace..].Trim();
            if (value.Length < 2 || value[0] != '"' || value[^1] != '"')
            {
                detail = $"Line {lineIndex + 1} value is not exactly quoted.";
                return false;
            }
            if (!fields.TryAdd(key, value[1..^1].Trim()))
            {
                detail = $"Vision field '{key}' is duplicated.";
                return false;
            }
        }

        string[] required =
        [
            "r_glow",
            "r_glowRadius0",
            "r_glowBloomCutoff",
            "r_glowBloomDesaturation",
            "r_glowBloomIntensity0",
            "r_filmEnable",
            "r_filmContrast",
            "r_filmBrightness",
            "r_filmDesaturation",
            "r_filmInvert",
            "r_filmLightTint",
            "r_filmDarkTint"
        ];
        string[] missing = required.Where(field => !fields.ContainsKey(field))
            .ToArray();
        if (missing.Length != 0)
        {
            status = MapRenderEditorPreviewVisionStatus.VisionFieldMissing;
            detail = $"Required fields are absent: {string.Join(", ", missing)}.";
            return false;
        }

        // SP 0x531A0 parses both desaturations as floats and 0x53F1C
        // passes them through. aftermath_walking uses values below -1.
        if (!TryBool(fields, "r_glow", out bool glowEnabled) ||
            !TryFloat(fields, "r_glowRadius0", out float glowRadius) ||
            !TryFloat(fields, "r_glowBloomCutoff", out float glowCutoff) ||
            !TryFloat(fields, "r_glowBloomDesaturation", out float glowDesaturation) ||
            !TryFloat(fields, "r_glowBloomIntensity0", out float glowIntensity) ||
            !TryBool(fields, "r_filmEnable", out bool filmEnabled) ||
            !TryFloat(fields, "r_filmContrast", out float filmContrast) ||
            !TryFloat(fields, "r_filmBrightness", out float filmBrightness) ||
            !TryFloat(fields, "r_filmDesaturation", out float filmDesaturation) ||
            !TryOptionalFloat(fields, "r_filmDesaturationDark", filmDesaturation, out float filmDesaturationDark) ||
            !TryBool(fields, "r_filmInvert", out bool filmInvert) ||
            !TryVector(fields, "r_filmLightTint", out Vector3 filmLightTint) ||
            !TryVector(fields, "r_filmDarkTint", out Vector3 filmDarkTint) ||
            !TryOptionalVector(fields, "r_filmMediumTint", (filmLightTint + filmDarkTint) * 0.5f, out Vector3 filmMediumTint) ||
            !TryOptionalBool(fields, "r_primaryLightUseTweaks", false, out bool useLightTweaks) ||
            !TryOptionalFloat(fields, "r_primaryLightTweakDiffuseStrength", 1f, out float diffuseStrength) ||
            !TryOptionalFloat(fields, "r_primaryLightTweakSpecularStrength", 1f, out float specularStrength))
        {
            detail = "One or more vision values have the wrong scalar/vector type.";
            return false;
        }

        if (!Between(glowRadius, 0f, MaximumGlowRadius) ||
            !Between(glowCutoff, 0f, 1f) ||
            !Between(glowDesaturation, -1f, 1f) ||
            !Between(glowIntensity, 0f, MaximumStrength) ||
            !Between(filmContrast, 0f, MaximumStrength) ||
            !Between(filmBrightness, -1f, 1f) ||
            !TintInRange(filmLightTint) ||
            !TintInRange(filmMediumTint) ||
            !TintInRange(filmDarkTint) ||
            !Between(diffuseStrength, 0f, MaximumStrength) ||
            !Between(specularStrength, 0f, MaximumStrength))
        {
            status = MapRenderEditorPreviewVisionStatus
                .VisionFieldValueOutOfRange;
            detail = "One or more required values are outside the supported renderer domain.";
            return false;
        }

        vision = new MapRenderEditorPreviewVisionState(
            name,
            new MapRenderEditorPreviewPrimaryLightVisionState(
                useLightTweaks,
                diffuseStrength,
                specularStrength),
            new MapRenderEditorPreviewFilmVisionState(
                filmEnabled,
                filmContrast,
                filmBrightness,
                filmDesaturation,
                filmDesaturationDark,
                filmInvert,
                filmLightTint,
                filmMediumTint,
                filmDarkTint),
            new MapRenderEditorPreviewGlowVisionState(
                glowEnabled,
                glowRadius,
                glowCutoff,
                glowDesaturation,
                glowIntensity));
        status = MapRenderEditorPreviewVisionStatus.Ready;
        return true;
    }

    private static bool TryBool(
        IReadOnlyDictionary<string, string> fields,
        string name,
        out bool value)
    {
        value = false;
        if (!fields.TryGetValue(name, out string? text) ||
            !int.TryParse(
                text,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int parsed) ||
            parsed is not (0 or 1))
        {
            return false;
        }
        value = parsed != 0;
        return true;
    }

    // PS3 default_mp.elf vision descriptor defaults: dark desaturation copies
    // desaturation, medium tint averages light/dark, and absent primary-light
    // tweaks use false/1/1. See MW2 dome_havana_lighting_vision_repair_20260912.
    private static bool TryOptionalBool(
        IReadOnlyDictionary<string, string> fields,
        string name,
        bool fallback,
        out bool value)
    {
        if (!fields.ContainsKey(name))
        {
            value = fallback;
            return true;
        }
        return TryBool(fields, name, out value);
    }

    private static bool TryOptionalFloat(
        IReadOnlyDictionary<string, string> fields,
        string name,
        float fallback,
        out float value)
    {
        if (!fields.ContainsKey(name))
        {
            value = fallback;
            return true;
        }
        return TryFloat(fields, name, out value);
    }

    private static bool TryOptionalVector(
        IReadOnlyDictionary<string, string> fields,
        string name,
        Vector3 fallback,
        out Vector3 value)
    {
        if (!fields.ContainsKey(name))
        {
            value = fallback;
            return true;
        }
        return TryVector(fields, name, out value);
    }

    private static bool TryFloat(
        IReadOnlyDictionary<string, string> fields,
        string name,
        out float value)
    {
        value = default;
        return fields.TryGetValue(name, out string? text) &&
               float.TryParse(
                   text,
                   NumberStyles.Float,
                   CultureInfo.InvariantCulture,
                   out value) &&
               float.IsFinite(value);
    }

    private static bool TryVector(
        IReadOnlyDictionary<string, string> fields,
        string name,
        out Vector3 value)
    {
        value = default;
        if (!fields.TryGetValue(name, out string? text))
            return false;
        string[] components = text.Split(
            (char[]?)null,
            StringSplitOptions.RemoveEmptyEntries);
        if (components.Length != 3 ||
            !float.TryParse(components[0], NumberStyles.Float,
                CultureInfo.InvariantCulture, out float x) ||
            !float.TryParse(components[1], NumberStyles.Float,
                CultureInfo.InvariantCulture, out float y) ||
            !float.TryParse(components[2], NumberStyles.Float,
                CultureInfo.InvariantCulture, out float z) ||
            !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
        {
            return false;
        }
        value = new Vector3(x, y, z);
        return true;
    }

    private static bool Between(float value, float minimum, float maximum) =>
        float.IsFinite(value) && value >= minimum && value <= maximum;

    private static bool TintInRange(Vector3 tint) =>
        Between(tint.X, 0f, MaximumTint) &&
        Between(tint.Y, 0f, MaximumTint) &&
        Between(tint.Z, 0f, MaximumTint);

    private static MapRenderEditorPreviewVisionResolution Failed(
        MapRenderEditorPreviewVisionStatus status,
        string detail) =>
        new(status, null, detail);
}
