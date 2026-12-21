# MapConverter

MapConverter converts supported IW3 and IW4 PC maps to PS3 IW4. It also converts supported IW4 PS3 multiplayer maps to Xbox 360.

Run MapConverter from the repository root.

```bash
dotnet run --project tools/MapConverter/MapConverter.csproj -- <arguments>
```

Use `--help` for conversion options. Quote paths that contain spaces.

## IW4x PC multiplayer map to PS3

In Studio's Map Converter, select **IW4 (IW4x)**. Choose the map fastfile, load
fastfile, IWD archive and stock IW4 PS3 fastfile folder. Select the menu factions
and destination folder, then choose **Convert**. The command line also lets you
prefer a particular PS3 donor map.

```bash
dotnet run --project tools/MapConverter/MapConverter.csproj -- \
  --game iw4 --platform pc \
  --map ../MW2/mapping/mp_xmas_rust/mp_xmas_rust.ff \
  --load ../MW2/mapping/mp_xmas_rust/mp_xmas_rust_load.ff \
  --iwd ../MW2/mapping/mp_xmas_rust/mp_xmas_rust.iwd \
  --source-fastfiles ../MW2/fastfiles \
  --bootstrap-fastfile ../MW2/fastfiles/mp_rust.ff \
  --factions tf141/opfor \
  --output "$HOME/Library/Application Support/rpcs3/dev_hdd0/game/BLUS30377/USRDIR/mods/maps/mp_xmas_rust"
```

Supply unsigned IW4 PC version 276 map and loading fastfiles and the matching IWD.
The PC reader follows the [OpenAssetTools IW4 layouts](https://github.com/Laupetin/OpenAssetTools/blob/main/src/Common/Game/IW4/IW4_Assets.h).
It reads the loading image through the `$levelbriefing` material and uses it for the
resident menu preview. Both screens use the native PS3 `2d` technique set.
For non-power-of-two BC images, the converter builds separate linear, resident
images up to 1024x576 for loading and 512x288 for the preview.
The adjacent `.arena` supplies the title, description and character settings.
`--factions` sets the PS3 menu profile in the generated UI fastfile. A shared
catalog can supply a different profile before the main map loads.
For `socom_141_arctic` and `opforce_arctic` in an `arctic` environment, select
`--factions tf141/opfor`. The converter binds the Arctic models from stock
`mp_derail.ff` to the profile's names inside this map. It keeps the PS3 team
labels and uses the map's USSR icons for the opposing team. The five opposing
head slots share four Arctic variants.

Christmas Rust includes both PS3 profiles in the main fastfile so it also
works with catalogs that select `us/russia`. Rangers and Airborne use the
same winter roster under their own character and viewhand names. Rangers
head icons, team emblems and the supply case come from stock `mp_highrise.ff`.
The map keeps the team labels selected by the loader.

Model geometry stays in the main fastfile. The target needs the original PS3
image packages for streamed stock textures. Keep the generated map PAK beside
the fastfiles for map-specific images. Conversion rejects resident images
with the PS3 image cache flag set.

For PC models with a collision LOD, the PS3 CPU reads positions and triangle
indices from main memory for both the collision LOD and LOD 0. Bullet marks
use LOD 0 even when the collision LOD is coarser. The converter retains the
source trees and builds missing trees for rigid LOD 0 sections. Conversion
stops if a required tree cannot be built.

For world impacts, the PS3 reads floats and packed normals from the vertex
layer buffer. The loader takes these bytes directly from the PHYSICAL cursor.
The IW4 PC rules place sounds after world geometry so a variable-length
sample cannot misalign that buffer. The linker rejects a world layer address
that is not four-byte aligned.

The PC XAnim reader packs animated and constant bone rotations into the PS3
simple and precision formats. Four-component rotations use 48-bit precision
keys in the short streams. Bone order, frame indices, translations and notify
events stay in their original order.

The F# rules in `Game/IW4/PC/Rules` compile in the existing `MapConverter.IW3`
project under `MapConverter.Game.IW4.PC.Rules`. They map PC material slots to PS3,
select native technique candidates, reserve second-pass state IDs, and size screen images.
IW4 PC conversion uses stock PS3 programs. It skips the D3D9 bytecode. Each
candidate must match the vertex layout and supply valid passes for every material
sharing the source set. The rules check texture and constant hashes, argument
counts, code sources, literals, custom sampler flags and render-state indices.
If no candidate fits, conversion stops before publishing any files.

On Christmas Rust, the standalone sleigh by the tanks uses its original color
texture with a separate opaque, unlit PS3 material. It keeps distance fog but
receives no scene shadows or specular highlights. The sleigh with reindeer keeps
its original lit material. The converter leaves the light grid unchanged.

Map-specific scripts, entity text and vision settings in the IWD take precedence
over the fastfile copies. Global mod scripts and IWD sound replacements remain
outside this conversion. Unsupported fastfile asset types stop conversion before publication.

Christmas Rust uses the green plastic case and orange glow pile from PS3
`mp_rust.ff` and the snow clouds from `mp_derail.ff`. Its FX script loads
`snow/snow_light_mp_subbase` from the map itself. The converter drops the
leftover Rust sandstorm placement.

For Christmas Rust, the converter imports PS3 sound aliases for impacts,
movement, physics, hurt breathing and UI text from stock multiplayer maps.
It follows secondary and chained aliases and reuses sounds already loaded by
the game. The example above uses stock Rust as the first donor. Streamed
effects keep their original references to the game's numbered sound packs.
Conversion stops before publication if a required alias is missing.

On Christmas Rust, Santa's first pass starts 30 seconds after the prematch
countdown ends. The reindeer sleigh travels east for 12 seconds at Y 800 and
Z 1000. Passes start 90 seconds apart. The map script reuses the reindeer
team from below the terrain and links a single Santa model to the sleigh.

Three single-LOD trees on Christmas Rust gain a lighter distant mesh. The
switch distances in map units are 1,550 for `hjk_tree_pine_sm`, 1,600 for
`foliage_xmas_tree` and 1,800 for `hjk_tree_pine_lg`. The converter thins
whole branches, keeps the Christmas lights aligned with the needles and
preserves the close meshes, trunks, collision and original draw distances.
Trees with authored distance meshes keep their existing LODs.

Loose `weapons/mp/*_mp` definitions in the IWD use the weapon source importer
and native PS3 templates from `common_mp.ff`. Christmas Rust uses the Colt
Anaconda template for Candy Cane and Ice Pick, and the M21 for M21 Arctic.
The M21 Arctic keeps only hide tags found on its view or world model.
PS3 checks aim-down-sights transitions even when aiming is disabled.
Candy Cane's missing ADS-down clip uses the matching stock Colt tactical
animation. The converter rejects looping ADS-up and ADS-down clips in the
IWD's main and hand-specific animation fields.
Where this IWD copies a nonempty sound map into `notetrackRumbleMap`, the
converter keeps the sound events and uses the PS3 template's rumble tracks.
This keeps sound aliases out of the limited rumble configstring table.
The converter applies the supplied fields, resolves map and shared assets, and
adds all five names to the map's existing precache script. At map startup
the script spawns native pickups beside two snowmen. The Candy Cane at
`(-108, 284, -224)` uses the throwable candy cane's world model in place of
the PC revolver. The M21 Arctic is at `(1552, 1056, -224)`. The original
entity overlay supplies the Ice Pick at `(1630, -213, -195)` by the third snowman.

Choose Frag, Semtex, C4 or Throwing Knife in Create-a-Class as usual. On Christmas Rust,
the map script swaps the equipped item after each spawn and keeps its ammo count.
C4 throws a present (`c4`) and the knife throws a candy cane
(`throwingknife_xmas_mp`). Both use the original HUD icons. The map uses separate
weapon names because `common_mp` takes precedence. Stock C4 tracking accepts
`c4`, and the map forwards its detonation signal to the stock `c4_mp` handler.

Frag and Semtex become snowballs in hand and in flight. The converter adds
two precached variants, `frag_grenade_snowball_mp` and `semtex_snowball_mp`.
Each uses the original PS3 grenade definition with three model fields replaced.
The meshes use the map's `mc/snow_soft2` material and the stock animation tags.
Frag retains its cookable fuse and Semtex retains its sticky projectile. The
original HUD icons distinguish the two. The saved class, menus, stock fastfiles
and other maps stay unchanged.

Point `--source-fastfiles` at the stock PS3 IW4 fastfiles. Shared multiplayer
assets are referenced by name. The optional `--bootstrap-fastfile` selects the
first donor map for native shader programs and missing images. Other multiplayer
and campaign maps in the directory supply additional assets. Review warnings
for technique substitutions
that can change shading and references absent from the supplied stock files.

Keep `<map>.ff`, `<map>_load.ff`, `<map>.pak` and `<map>_ui.ff` together.
The named image package supplies streamed map and loading textures. Resident
screens carry their own pixels. The command leaves the map catalog unchanged.

## IW3 conversion dependencies

MapConverter reads IW3 PC and PS3 fastfiles in process. Its PC zone readers and
asset exporters live in `Game/IW3/PC/Readers` and `Game/IW3/PC/Assets`.
The F# project `tools/MapConverter.IW3` owns the shared conversion rules,
platform-specific rules, PC IWD archive handling, and the IWI6 header.
`ShaderConvert` owns D3D9 shader conversion and IW3 technique metadata.
MapConverter builds the version 22 D3DBSP and passes it to the IW4 linker.
OpenAssetTools is the reference for the IW3 PC formats.

Studio and MapConverter bundle the native LAME MP3 library on Windows x64, macOS
(Apple Silicon and Intel), and Linux (glibc, x64 and arm64). The first build
downloads the pinned native ZIPs for the target platform, checks their SHA-256
hashes and extracts them with MSBuild. The LAME package includes the license,
source, conda recipe and patches. Users install only Studio or MapConverter.

IW3 PC conversion preserves existing MP3 frames. For loaded sounds it accepts
8- or 16-bit PCM. For streamed RIFF/WAVE files it accepts mono or stereo integer
PCM (8, 16, 24 or 32 bits) and IEEE float (32 or 64 bits). It encodes these
samples in memory and writes an ID3-tagged MP3 to the PS3 sound package.

## Xbox 360 multiplayer map

```bash
dotnet run --project tools/MapConverter/MapConverter.csproj -- \
  to-xbox360 ps3/mp_pitch.ff xbox/imagefile7.tsv xbox/mp_pitch.ff
```

The input fastfile supplies the map geometry, lighting layout, collision, models, animations, materials, entities, and scripts. The encoder must place `imagefile7.pak` beside its TSV index. The index has one tab-separated row per image with no header. Its columns are the asset name, width, height, Xenon D3D format, mip count, uncompressed tiled byte count, map type (3 for 2D or 5 for a cube), start offset, and exclusive end offset. Numeric fields are decimal. Each range holds one zlib-compressed Xbox texture mip chain. Regenerate the package and index together when texture content or baked lighting changes.

The output targets the retail Xbox zone layout (`0x10D`) and uses the unsigned `IWffu100` container. Retail Xbox 360 multiplayer maps shipped in the signed format. For development, use the resulting `mp_pitch.ff` with its matching `imagefile7.pak` on a loader that accepts unsigned Xbox fastfiles and mounts image package 7. The TSV is a linker input. The pitch's seven custom PS3 sun and shadow technique sets resolve to their stock Xbox counterparts by name. The target game must supply those native shader programs.
