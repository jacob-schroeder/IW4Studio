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

public static class XAssetTopLevelDispatch
{
    public static XAssetTopLevelDispatchKind Classify(XAssetType assetType) =>
        XAssetTypeDispatchCatalog.IsNativeNoOp(assetType) ? XAssetTopLevelDispatchKind.NativeNoOp :
        XAssetDispatcher.Lookup(assetType) == null ? XAssetTopLevelDispatchKind.Unsupported :
        XAssetTopLevelDispatchKind.PointerWrapper;
}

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
        Kind.PhysPreset => (d,c,p,x) => d.presets.LoadFromAssetPointer(c,p,x),
        Kind.PhysCollmap => (d,c,p,x) => d.physics.LoadFromAssetPointer(c,p,x),
        Kind.XAnim => (d,c,p,x) => d.animations.LoadFromAssetPointer(c,p,x),
        Kind.XModelSurfs => (d,c,p,x) => d.surfaces.LoadFromAssetPointer(c,p,x),
        Kind.XModel => (d,c,p,x) => d.models.LoadFromAssetPointer(c,p,x),
        Kind.Material => (d,c,p,x) => d.materials.LoadFromAssetPointer(c,p,x),
        Kind.PixelShader => (d,c,p,x) => d.shaders.LoadFromAssetPointer(c,p,MaterialShaderKind.Pixel,x),
        Kind.VertexShader => (d,c,p,x) => d.shaders.LoadFromAssetPointer(c,p,MaterialShaderKind.Vertex,x),
        Kind.Techset => (d,c,p,x) => d.techniques.LoadFromAssetPointer(c,p,x),
        Kind.Image => (d,c,p,x) => d.images.LoadFromAssetPointer(c,p,x),
        Kind.Sound => (d,c,p,x) => d.aliases.LoadFromAssetPointer(c,p,x),
        Kind.LoadedSound => (d,c,p,x) => d.audio.LoadFromAssetPointer(c,p,x),
        Kind.SndCurve => (d,c,p,x) => d.curves.LoadFromAssetPointer(c,p,x),
        Kind.ColMapSp => (d,c,p,x) => d.collision.LoadFromAssetPointer(c,p,x,Kind.ColMapSp),
        Kind.ColMapMp => (d,c,p,x) => d.collision.LoadFromAssetPointer(c,p,x,Kind.ColMapMp),
        Kind.ComMap => (d,c,p,x) => d.common.LoadFromAssetPointer(c,p,x),
        Kind.GameMapMp => (d,c,p,x) => d.multi.LoadFromAssetPointer(c,p,x),
        Kind.GameMapSp => (d,c,p,x) => d.single.LoadFromAssetPointer(c,p,x),
        Kind.MapEnts => (d,c,p,x) => d.entities.LoadFromAssetPointer(c,p,x),
        Kind.AddonMapEnts => (d,c,p,x) => d.addons.LoadFromAssetPointer(c,p,x),
        Kind.FxMap => (d,c,p,x) => d.worldFx.LoadFromAssetPointer(c,p,x),
        Kind.GfxMap => (d,c,p,x) => d.world.LoadFromAssetPointer(c,p,x),
        Kind.LightDef => (d,c,p,x) => d.lights.LoadFromAssetPointer(c,p,x),
        Kind.Font => (d,c,p,x) => d.fonts.LoadFromAssetPointer(c,p,x),
        Kind.MenuFile => (d,c,p,x) => d.menus.LoadFromAssetPointer(c,p,x),
        Kind.Menu => (_,c,p,x) => new MenuDefLoader().LoadFromAssetPointer(c,p,x),
        Kind.Localize => (d,c,p,x) => d.translations.LoadFromAssetPointer(c,p,x),
        Kind.Weapon => (d,c,p,x) => d.weapons.LoadFromAssetPointer(c,p,x),
        Kind.Fx => (d,c,p,x) => d.effects.LoadFromAssetPointer(c,p,x),
        Kind.ImpactFx => (d,c,p,x) => d.impacts.LoadFromAssetPointer(c,p,x),
        Kind.RawFile => (d,c,p,x) => d.files.LoadFromAssetPointer(c,p,x),
        Kind.StringTable => (d,c,p,x) => d.tables.LoadFromAssetPointer(c,p,x),
        Kind.LeaderboardDef => (d,c,p,x) => d.leaderboards.LoadFromAssetPointer(c,p,x),
        Kind.StructuredDataDef => (d,c,p,x) => d.schemas.LoadFromAssetPointer(c,p,x),
        Kind.Tracer => (d,c,p,x) => d.tracers.LoadFromAssetPointer(c,p,x),
        Kind.Vehicle => (d,c,p,x) => d.vehicles.LoadFromAssetPointer(c,p,x),
        _ => null
    };

    public IReadOnlyList<XAssetLoadResult> LoadAll(FastFileCursor cursor, XAssetListSnapshot assetList, DbLoadContext context)
    {
        var output = new List<XAssetLoadResult>(assetList.AssetCount);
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
                output.Add(new(index, value, scope.Complete(cursor.Offset)));
            }
            finally
            {
                if (!scope.IsClosed) scope.Discard(cursor.Offset);
                context.EndAssetRowMaterialization(scope);
            }
        }
        return output;
    }
}
