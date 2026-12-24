using System.Globalization;
using IW4.Render.Assets;
using static IW4.Render.EditorPreview.MapRenderCreateArtLexer;

namespace IW4.Render.EditorPreview;

internal static partial class MapRenderEditorPreviewCreateArtFogResolver
{
    // Follow the stock startup entry points only. A later checkpoint or
    // cinematic can select a different preset from the same table.
    private static MapRenderEditorPreviewCreateArtFogResolution ResolveCampaign(
        string mapName, long revision, IMapRenderCanonicalRawFileProvider provider, MapRenderCampaignView view)
    {
        string tableName = $"maps/createart/{mapName}_fog.gsc";
        var tableFailure = ReadScript(tableName, revision, provider, out string tableScript);
        if (tableFailure is { Status: not MapRenderEditorPreviewCreateArtFogStatus.CanonicalRawFileAbsent })
            return tableFailure;

        string table = FindFunctionBody(tableScript, "main") ?? tableScript;
        if (tableFailure is null)
        {
            var result = ResolveCommands(tableName, table);
            if (result.Status != MapRenderEditorPreviewCreateArtFogStatus.SetExpFogMissing)
                return result;
        }

        string mapScriptName = $"maps/{mapName}.gsc";
        var failure = ReadScript(mapScriptName, revision, provider, out string script);
        if (failure is { Status: not MapRenderEditorPreviewCreateArtFogStatus.CanonicalRawFileAbsent })
            return failure;
        string main = FindFunctionBody(script, "main") ?? string.Empty;
        if (Calls(main, @"maps\af_chase_knife_fight::init_main_and_ending_common_stuff") &&
            Calls(main, @"maps\af_chase_knife_fight::startpoint_catchup"))
            return ResolveEnding(revision, provider);

        string start = DefaultStart(script, main);
        if (tableFailure is not null)
        {
            // The ground player has a separate naked vision from the gunner's thermal slot.
            if (CalledBody(script, start, "gameplay_logic") is not { } gameplay)
                return DisabledFog(null);
            return TryReadImmediateVision(gameplay, "set_vision_set_player", out string playerVision)
                ? DisabledFog(playerVision)
                : MissingFog(mapScriptName);
        }

        string init = CalledBody(script, main, "global_inits") ?? main;
        if (!Calls(init, $@"maps\createart\{mapName}_fog::main"))
            return MissingFog(tableName);

        string commands = init;
        if (CalledBody(script, start, "start_underwater", "AA_intro_init", "underwater_sequence",
                "below_water_art_and_ambient_setup") is { } underwater)
        {
            // water_monitor compares the player's eye against org_water_level.
            // The navigation camera can open on deck, past the scripted dive.
            commands = underwater;
            try
            {
                if (view.IsAboveWater() && FindFunctionBody(script, "water_vision_management") is { } monitor &&
                    CalledBody(script, monitor, "above_water_art_and_ambient_setup") is { } surface)
                    commands = surface;
            }
            catch (InvalidDataException error)
            {
                return Failed(MapRenderEditorPreviewCreateArtFogStatus.SetExpFogMalformed, error.Message);
            }
        }
        else if (StartsWithIntro(main) && FindFunctionBody(script, "intro_main") is { } intro &&
                 Calls(intro, @"maps\dc_crashsite::AA_crash_site_init"))
        {
            const string crashSite = "maps/dc_crashsite.gsc";
            if (ReadScript(crashSite, revision, provider, out string crash) is { } crashFailure)
                return crashFailure;
            string setup = FindFunctionBody(crash, "AA_crash_site_init") ?? string.Empty;
            commands = CalledBody(crash, setup, "AAA_sequence_player_crash_site") ?? string.Empty;
        }

        return MapRenderNamedFog.TryRead(table, commands, out string[] fields, out string? vision)
            ? CreateFog(tableName, fields, vision)
            : MissingFog(tableName);
    }

    // _load.gsc runs the first registered logic function after the default start.
    private static bool StartsWithIntro(string main) =>
        TryReadCalls(main, "add_start", out var starts) &&
        starts.Count > 0 && TrySplitTopLevel(starts[0], out string[] args, out _) && args.Length == 4 &&
        args[3].Equals("::intro_main", StringComparison.OrdinalIgnoreCase);

    private static string DefaultStart(string script, string main)
    {
        if (!TryReadCalls(main, "default_start", out var calls) || calls.Count != 1 ||
            !calls[0].TrimStart().StartsWith("::", StringComparison.Ordinal))
            return string.Empty;
        return FindFunctionBody(script, calls[0].Trim()[2..]) ?? string.Empty;
    }

    private static string? CalledBody(string script, string caller, params ReadOnlySpan<string> functions)
    {
        foreach (string function in functions)
        {
            if (!Calls(caller, function) || FindFunctionBody(script, function) is not { } body)
                return null;
            caller = body;
        }
        return caller;
    }

    private static bool TryReadImmediateVision(string body, string function, out string vision)
    {
        vision = string.Empty;
        return TryReadCalls(body, function, out var calls) &&
            TryReadSelection(calls, out vision, out string time) &&
            float.TryParse(time, NumberStyles.Float, CultureInfo.InvariantCulture, out float seconds) && seconds == 0;
    }

    private static MapRenderEditorPreviewCreateArtFogResolution ResolveEnding(
        long revision, IMapRenderCanonicalRawFileProvider provider)
    {
        const string mission = "maps/af_chase_knife_fight.gsc";
        const string tableName = "maps/createart/af_chase_fog.gsc";
        const string player = "maps/_aftermath_player.gsc";
        if (ReadScript(mission, revision, provider, out string script) is { } missionFailure)
            return missionFailure;
        string init = FindFunctionBody(script, "init_main_and_ending_common_stuff") ?? string.Empty;
        string wakeup = FindFunctionBody(script, "wakeup_after_crash") ?? string.Empty;
        if (!Calls(init, @"maps\createart\af_chase_fog::main") ||
            CalledBody(script, wakeup, "ending_common") is not { } ending ||
            !Calls(ending, @"maps\_aftermath_player::aftermath_style_walking"))
            return MissingFog(mission);

        if (ReadScript(tableName, revision, provider, out string table) is { } tableFailure)
            return tableFailure;
        if (ReadScript(player, revision, provider, out string aftermath) is { } playerFailure)
            return playerFailure;

        // The wakeup sequence overrides the shared table's opening fog and
        // selects vision separately, before the later knife-fight effects.
        if (FindFunctionBody(aftermath, "aftermath_style_walking") is not { } walking ||
            !TryReadImmediateVision(walking, "set_vision_set", out string vision) ||
            !MapRenderNamedFog.TryRead(FindFunctionBody(table, "main") ?? table, ending, out string[] fields, out _))
            return MissingFog(mission);
        return CreateFog(tableName, fields, vision);
    }

    // SP default.elf clears the slots at 0x3343E0 and selects slot 0 at
    // 0x453E8. R_SetFrameFog clears the backend state at 0x34E690.
    private static MapRenderEditorPreviewCreateArtFogResolution DisabledFog(string? vision) =>
        new(MapRenderEditorPreviewCreateArtFogStatus.Disabled, null, "No campaign fog command selected.")
        {
            VisionName = vision
        };
}
