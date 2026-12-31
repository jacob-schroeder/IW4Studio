using IW4.Game.Assets;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Zone;
using IW4.Game.IO;
using IW4.Game.Pointers;
using IW4.Runtime.Database;
using IW4.Loaders.Database;
using IW4.Loaders.Assets.ComWorld;
using IW4.Loaders.Assets.ColMap;
using IW4.Loaders.Assets.Font;
using IW4.Loaders.Assets.Fx;
using IW4.Loaders.Assets.FxMap;
using IW4.Loaders.Assets.GameMap;
using IW4.Loaders.Assets.GfxMap;
using IW4.Loaders.Assets.ImpactFx;
using IW4.Loaders.Assets.Image;
using IW4.Loaders.Assets.Leaderboard;
using IW4.Loaders.Assets.LightDef;
using IW4.Loaders.Assets.Localize;
using IW4.Loaders.Assets.MapEnts;
using IW4.Loaders.Assets.Material;
using IW4.Loaders.Assets.Menu;
using IW4.Loaders.Assets.Physics;
using IW4.Loaders.Assets.RawFile;
using IW4.Loaders.Assets.Sound;
using IW4.Loaders.Assets.StringTable;
using IW4.Loaders.Assets.StructuredData;
using IW4.Loaders.Assets.TechniqueSet;
using IW4.Loaders.Assets.Tracer;
using IW4.Loaders.Assets.Vehicle;
using IW4.Loaders.Assets.Weapon;
using IW4.Loaders.Assets.XAnim;
using IW4.Loaders.Assets.XModel;
using Kind = IW4.Game.Zone.XAssetType;

namespace IW4.Loaders.Assets;

// Classify top-level headers here so the row reader and dispatcher agree on pointer handling.
public static class XAssetTopLevelDispatch
{
    public static XAssetTopLevelDispatchKind Classify(XAssetType assetType) =>
        XAssetTypeDispatchCatalog.IsNativeNoOp(assetType) ? XAssetTopLevelDispatchKind.NativeNoOp :
        XAssetDispatcher.Lookup(assetType) == null ? XAssetTopLevelDispatchKind.Unsupported :
        XAssetTopLevelDispatchKind.PointerWrapper;
}

// Native no-op asset types retain their opaque header word without body loading or canonical registration.
public sealed class XAssetDispatcher
{
    readonly PhysPresetLoader presets = new();
    readonly PhysCollmapLoader physics = new();
    readonly XAnimPartsLoader animations = new();
    readonly XModelSurfsLoader surfaces = new();
    readonly XModelLoader models = new();
    readonly MaterialLoader materials = new();
    readonly MaterialShaderLoader shaders = new();
    readonly MaterialTechniqueSetLoader techniques = new();
    readonly GfxImageLoader images = new();
    readonly SoundAliasListLoader aliases = new();
    readonly LoadedSoundLoader audio = new();
    readonly SndCurveLoader curves = new();
    readonly ClipMapLoader collision = new();
    readonly ComWorldLoader common = new();
    readonly GameWorldMpLoader multi = new();
    readonly GameWorldSpLoader single = new();
    readonly MapEntsLoader entities = new();
    readonly AddonMapEntsLoader addons = new();
    readonly FxWorldLoader worldFx = new();
    readonly GfxWorldLoader world = new();
    readonly LightDefLoader lights = new();
    readonly FontLoader fonts = new();
    readonly MenuFileLoader menus = new();
    readonly LocalizeLoader translations = new();
    readonly WeaponLoader weapons = new();
    readonly FxEffectDefLoader effects = new();
    readonly FxImpactTableLoader impacts = new();
    readonly RawFileLoader files = new();
    readonly StringTableLoader tables = new();
    readonly LeaderboardDefLoader leaderboards = new();
    readonly StructuredDataDefSetLoader schemas = new();
    readonly TracerDefLoader tracers = new();
    readonly VehicleDefLoader vehicles = new();

    internal delegate BaseAsset Route(XAssetDispatcher dispatcher, FastFileCursor source, XPointerReference field, DbLoadContext db);

    internal static Route? Lookup(Kind type) => type switch
    {
        Kind.PhysPreset => (dispatcher, cursor, pointer, context) =>
            dispatcher.presets.LoadFromAssetPointer(cursor, pointer, context),
        Kind.PhysCollmap => (dispatcher, cursor, pointer, context) =>
            dispatcher.physics.LoadFromAssetPointer(cursor, pointer, context),
        Kind.XAnim => (dispatcher, cursor, pointer, context) =>
            dispatcher.animations.LoadFromAssetPointer(cursor, pointer, context),
        Kind.XModelSurfs => (dispatcher, cursor, pointer, context) =>
            dispatcher.surfaces.LoadFromAssetPointer(cursor, pointer, context),
        Kind.XModel => (dispatcher, cursor, pointer, context) =>
            dispatcher.models.LoadFromAssetPointer(cursor, pointer, context),
        Kind.Material => (dispatcher, cursor, pointer, context) =>
            dispatcher.materials.LoadFromAssetPointer(cursor, pointer, context),
        Kind.PixelShader => (dispatcher, cursor, pointer, context) =>
            dispatcher.shaders.LoadFromAssetPointer(cursor, pointer, MaterialShaderKind.Pixel, context),
        Kind.VertexShader => (dispatcher, cursor, pointer, context) =>
            dispatcher.shaders.LoadFromAssetPointer(cursor, pointer, MaterialShaderKind.Vertex, context),
        Kind.Techset => (dispatcher, cursor, pointer, context) =>
            dispatcher.techniques.LoadFromAssetPointer(cursor, pointer, context),
        Kind.Image => (dispatcher, cursor, pointer, context) =>
            dispatcher.images.LoadFromAssetPointer(cursor, pointer, context),
        Kind.Sound => (dispatcher, cursor, pointer, context) =>
            dispatcher.aliases.LoadFromAssetPointer(cursor, pointer, context),
        Kind.LoadedSound => (dispatcher, cursor, pointer, context) =>
            dispatcher.audio.LoadFromAssetPointer(cursor, pointer, context),
        Kind.SndCurve => (dispatcher, cursor, pointer, context) =>
            dispatcher.curves.LoadFromAssetPointer(cursor, pointer, context),
        Kind.ColMapSp => (dispatcher, cursor, pointer, context) =>
            dispatcher.collision.LoadFromAssetPointer(cursor, pointer, context, Kind.ColMapSp),
        Kind.ColMapMp => (dispatcher, cursor, pointer, context) =>
            dispatcher.collision.LoadFromAssetPointer(cursor, pointer, context, Kind.ColMapMp),
        Kind.ComMap => (dispatcher, cursor, pointer, context) =>
            dispatcher.common.LoadFromAssetPointer(cursor, pointer, context),
        Kind.GameMapMp => (dispatcher, cursor, pointer, context) =>
            dispatcher.multi.LoadFromAssetPointer(cursor, pointer, context),
        Kind.GameMapSp => (dispatcher, cursor, pointer, context) =>
            dispatcher.single.LoadFromAssetPointer(cursor, pointer, context),
        Kind.MapEnts => (dispatcher, cursor, pointer, context) =>
            dispatcher.entities.LoadFromAssetPointer(cursor, pointer, context),
        Kind.AddonMapEnts => (dispatcher, cursor, pointer, context) =>
            dispatcher.addons.LoadFromAssetPointer(cursor, pointer, context),
        Kind.FxMap => (dispatcher, cursor, pointer, context) =>
            dispatcher.worldFx.LoadFromAssetPointer(cursor, pointer, context),
        Kind.GfxMap => (dispatcher, cursor, pointer, context) =>
            dispatcher.world.LoadFromAssetPointer(cursor, pointer, context),
        Kind.LightDef => (dispatcher, cursor, pointer, context) =>
            dispatcher.lights.LoadFromAssetPointer(cursor, pointer, context),
        Kind.Font => (dispatcher, cursor, pointer, context) =>
            dispatcher.fonts.LoadFromAssetPointer(cursor, pointer, context),
        Kind.MenuFile => (dispatcher, cursor, pointer, context) =>
            dispatcher.menus.LoadFromAssetPointer(cursor, pointer, context),
        Kind.Menu => (_, cursor, pointer, context) =>
            new MenuDefLoader().LoadFromAssetPointer(cursor, pointer, context),
        Kind.Localize => (dispatcher, cursor, pointer, context) =>
            dispatcher.translations.LoadFromAssetPointer(cursor, pointer, context),
        Kind.Weapon => (dispatcher, cursor, pointer, context) =>
            dispatcher.weapons.LoadFromAssetPointer(cursor, pointer, context),
        Kind.Fx => (dispatcher, cursor, pointer, context) =>
            dispatcher.effects.LoadFromAssetPointer(cursor, pointer, context),
        Kind.ImpactFx => (dispatcher, cursor, pointer, context) =>
            dispatcher.impacts.LoadFromAssetPointer(cursor, pointer, context),
        Kind.RawFile => (dispatcher, cursor, pointer, context) =>
            dispatcher.files.LoadFromAssetPointer(cursor, pointer, context),
        Kind.StringTable => (dispatcher, cursor, pointer, context) =>
            dispatcher.tables.LoadFromAssetPointer(cursor, pointer, context),
        Kind.LeaderboardDef => (dispatcher, cursor, pointer, context) =>
            dispatcher.leaderboards.LoadFromAssetPointer(cursor, pointer, context),
        Kind.StructuredDataDef => (dispatcher, cursor, pointer, context) =>
            dispatcher.schemas.LoadFromAssetPointer(cursor, pointer, context),
        Kind.Tracer => (dispatcher, cursor, pointer, context) =>
            dispatcher.tracers.LoadFromAssetPointer(cursor, pointer, context),
        Kind.Vehicle => (dispatcher, cursor, pointer, context) =>
            dispatcher.vehicles.LoadFromAssetPointer(cursor, pointer, context),
        _ => null
    };

    public IReadOnlyList<XAssetLoadResult> LoadAll(FastFileCursor cursor, XAssetListSnapshot assetList, DbLoadContext context)
    {
        // Save validation needs the target's memory breakdown and roots. Dependencies
        // still go through every registration, fixup and row completion check.
        var output = context.RetainAssetRows ? new List<XAssetLoadResult>(assetList.AssetCount) : null;
        int completed = 0;
        Func<XFileBlockType, int> position = context.Blocks.GetPosition;
        Ps3ZoneMemory previous = output is null ? default : Ps3ZoneMemory.MeasurePersistent(position);
        foreach (var row in assetList.Assets)
        {
            var type = row.Type;
            int index = row.Index;
            context.AssetProgress?.Invoke(new(context.CurrentFastFileSourceName, index + 1, assetList.AssetCount, type));
            var scope = context.BeginAssetRowMaterialization(row, cursor.Offset);
            try
            {
                BaseAsset? value = null;
                if (XAssetTypeDispatchCatalog.IsNativeNoOp(type))
                {
                    if (!row.IsOpaqueHeader)
                        throw new InvalidDataException($"XAsset[{index}] {type} must preserve its native opaque header classification.");
                }
                else if (row.AssetPointer.Type != PointerType.Null)
                {
                    var route = Lookup(type);
                    if (route == null)
                    {
                        scope.Discard(cursor.Offset, unsupported: true);
                        throw new NotSupportedException($"XAsset[{index}] has unsupported type {type}; an incomplete XZone cannot be registered.");
                    }
                    value = route(this, cursor, row.AssetPointer.Untyped, context);
                }
                if (output is null)
                    scope.CompleteWithoutResult(cursor.Offset);
                else
                {
                    Ps3ZoneMemory current = Ps3ZoneMemory.MeasurePersistent(position);
                    output.Add(new(index, value, scope.Complete(cursor.Offset)) { PersistentMemory = current - previous });
                    previous = current;
                }
                completed++;
            }
            finally
            {
                if (!scope.IsClosed) scope.Discard(cursor.Offset);
                context.EndAssetRowMaterialization(scope);
            }
        }
        if (completed != assetList.AssetCount)
            throw new InvalidDataException($"DB_LoadXFile materialized {completed} of {assetList.AssetCount} XAssets; an incomplete XZone cannot be registered.");
        return output is null ? [] : output.AsReadOnly();
    }
}
