namespace MapConverter.Game.IW4.PC.Rules

open System
open System.IO
open System.Text
open System.Text.RegularExpressions

module internal Iw4PcScriptRules =
    // The IWD parks one reindeer team below the map. Leave the separate
    // sleigh by the tanks in place and reuse the team and rider on every pass.
    let private flyby = """
xmasFlybyInit()
{
    precacheModel( "playermodel_myers_santa_claus" );
    models = getEntArray( "script_model", "classname" );
    for ( i = 0; i < models.size; i++ )
    {
        if ( models[i].model == "h1_mp_crash_snow_xmas_sleigh_with_reindeer_01_dlc4" )
        {
            level thread xmasFlyby( models[i] );
            return;
        }
    }
}

xmasFlyby( sleigh )
{
    level endon( "game_ended" );
    sleigh notSolid();
    sleigh hide();
    level waittill( "prematch_over" );
    wait 30;

    start = (-4600, 800, 1000);
    finish = (5600, 800, 1000);
    sleigh.angles = (0, 0, 0);
    sleigh.origin = start;
    santa = spawn( "script_model", start );
    santa setModel( "playermodel_myers_santa_claus" );
    santa notSolid();
    santa linkTo( sleigh, "tag_origin", (-6, 0, 30), (0, 0, 0) );

    for ( ;; )
    {
        sleigh show();
        santa show();
        sleigh moveTo( finish, 12 );
        sleigh waittill( "movedone" );
        santa hide();
        sleigh hide();
        wait 1;
        sleigh.origin = start;
        wait 77;
    }
}
"""

    let ApplyMapScript(map, path, bytes: byte[]) =
        let read () = Encoding.Latin1.GetString(bytes, 0, bytes.Length - 1)
        let write (source: string) = Encoding.Latin1.GetBytes(source + "\000")
        match map, path with
        | "mp_xmas_rust", "maps/mp/mp_xmas_rust.gsc" ->
            let source = read ()
            let anchor = @"maps\mp\_load::main();"
            let offset = source.IndexOf(anchor, StringComparison.Ordinal)
            if offset < 0 then raise (InvalidDataException $"Missing map startup in '{path}'.")
            let startup = "xmasFlybyInit();\r\n\t"
            write (source.Insert(offset, startup) + flyby.ReplaceLineEndings("\r\n"))
        | "mp_xmas_rust", "maps/mp/mp_xmas_rust_fx.gsc" ->
            // The map owns this effect under snow/. Keep its script key.
            let source = (read ()).Replace("\"weather/snow_light_mp_subbase\"", "\"snow/snow_light_mp_subbase\"")
            write (Regex.Replace(source, """(?m)^[ \t]*//level\._effect\[\s*"sand_storm_light"\s*\][^\r\n]*\r?\n""", ""))
        | "mp_xmas_rust", "maps/createfx/mp_xmas_rust_fx.gsc" ->
            // The IWD disabled Rust's storm definition but still places it.
            // Consume only this entity's field assignments.
            let storm = """(?m)^[ \t]*ent = createOneshotEffect\( "sand_storm_light" \);\r?\n(?:[ \t]*ent\.v\[[^\r\n]*\r?\n)+"""
            write (Regex.Replace(read (), storm, ""))
        | _ -> bytes
