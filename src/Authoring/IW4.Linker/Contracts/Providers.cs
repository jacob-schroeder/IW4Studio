using IW4.Game.Assets;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.ComWorld;
using IW4.Game.Assets.Font;
using IW4.Game.Assets.Fx;
using IW4.Game.Assets.FxMap;
using IW4.Game.Assets.GameMap;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.ImpactFx;
using IW4.Game.Assets.Leaderboard;
using IW4.Game.Assets.LightDef;
using IW4.Game.Assets.Localize;
using IW4.Game.Assets.MapEnts;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.Menu;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.RawFile;
using IW4.Game.Assets.Sound;
using IW4.Game.Assets.StringTable;
using IW4.Game.Assets.StructuredData;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Assets.Tracer;
using IW4.Game.Assets.Vehicle;
using IW4.Game.Assets.XAnim;
using IW4.Game.Assets.XModel;
using IW4.Game.Zone;
using IW4.Linker.Plans;
using Kind = IW4.Game.Zone.XAssetType;
using Weapon = IW4.Game.Assets.Weapon.WeaponAsset;

namespace IW4.Linker.Contracts;

// Provider occurrences retain precedence order, including duplicate logical keys.
// The frozen identity catalog travels with subsets and merged pools.
public sealed class LinkAssetPool
{
    readonly LinkAssetFrozenIdentityCatalog identities;
    public IReadOnlyList<LinkAssetProvider> Providers { get; }

    public LinkAssetPool(IEnumerable<LinkAssetProviderSource> providers, Action<string>? warningSink = null)
        : this(providers, new LinkAssetFrozenIdentityCatalog(), warningSink) { }

    LinkAssetPool(IEnumerable<LinkAssetProviderSource> providers, LinkAssetFrozenIdentityCatalog initial, Action<string>? warn)
    {
        var batch = LinkInput.Copy(providers, "Link asset provider sources cannot contain null.");
        var context = new LinkAssetFreezeContext(initial);
        var items = Array.ConvertAll(batch, source => new LinkAssetProvider(source, context, warn));
        // Freeze every provider before finalizing shared imported identities.
        context.Complete();
        (identities, Providers) = (context.Catalog, Array.AsReadOnly(items));
    }

    LinkAssetPool(LinkAssetFrozenIdentityCatalog catalog, LinkAssetProvider[] items)
        => (identities, Providers) = (catalog, Array.AsReadOnly(items));

    LinkAssetPool Filter(HashSet<AssetKey> keys, bool include)
        => new(identities, Providers.Where(provider => keys.Contains(provider.Key) == include).ToArray());

    public LinkAssetPool ForKeys(IEnumerable<AssetKey> keys) => Filter(keys.ToHashSet(), true);

    public LinkAssetPool WithoutProviders(IEnumerable<AssetKey> assets)
    {
        ArgumentNullException.ThrowIfNull(assets);
        return Filter(assets.Select(key => key.IsValid ? key :
            throw new ArgumentException("Removed provider keys must be constructed and valid.", nameof(assets))).ToHashSet(), false);
    }

    public LinkAssetPool WithHighestPrecedencePool(LinkAssetPool providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        return new(identities.Merge(providers.identities), [.. providers.Providers, .. Providers]);
    }

    LinkAssetPool Extend(IEnumerable<LinkAssetProviderSource> providers) => new(providers, identities.Clone(), null);

    public LinkAssetPool WithHighestPrecedenceProviders(IEnumerable<LinkAssetProviderSource> providers)
    {
        var batch = Extend(providers);
        return new(batch.identities, [.. batch.Providers, .. Providers]);
    }

    public LinkAssetPool WithReplacedProvider(LinkAssetProvider provider, LinkAssetProviderSource replacement,
        out LinkAssetProvider current)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(replacement);
        var items = Providers.ToArray();
        int slot = Array.IndexOf(items, provider);
        if (slot == -1)
            throw new ArgumentException("The provider is absent from this pool.", nameof(provider));
        var change = Extend([replacement]);
        current = change.Providers[0];
        if (current.WireIdentity != provider.WireIdentity)
            throw new InvalidDataException("A replacement must keep the selected provider's wire identity.");
        items[slot] = current;
        return new(change.identities, items);
    }
}

// A provider's storage graph owns native traversal, dependencies and layout.
// Mutable definitions and loader resolvers do not survive the pool freeze.
public sealed class LinkAssetProvider
{
    public AssetKey Key { get; }
    public Kind SerializedType { get; }
    internal AssetLinkPlan Plan { get; }
    public string OriginalSerializedName => Plan.OriginalSerializedName;
    public bool IsReferencePlaceholder => Plan.IsReferencePlaceholder;
    internal (AssetKey, Kind, string, bool) WireIdentity =>
        (Key, SerializedType, OriginalSerializedName, IsReferencePlaceholder);

    readonly List<(Kind Type, string Name, string Field)>? named;

    internal LinkAssetProvider(LinkAssetProviderSource source, LinkAssetFreezeContext freezeContext, Action<string>? warningSink)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(freezeContext);
        var definition = source.Definition;
        ArgumentNullException.ThrowIfNull(definition);
        var scope = freezeContext.Bind(source.ImportedDefinition, source.ImportResolver, source.Disposition);

        SerializedType = definition.SerializedAssetType;
        if (!Enum.IsDefined(SerializedType))
            throw new ArgumentOutOfRangeException(nameof(definition), SerializedType, "Provider serialized type must be a defined XAssetType.");
        var name = source.SerializedName ??
            throw new ArgumentException("Provider definition has no serialized name.", nameof(definition));
        Key = AssetKey.FromWireName(CanonicalAssetFamily.FromSerializedType(SerializedType), name);
        var images = source.ImageStreamReferences;
        if (images.Count > 0 && SerializedType != Kind.Image)
            throw new ArgumentException($"{SerializedType} providers cannot carry GfxImage stream references.", nameof(source));

        T Require<T>()
        {
            if (definition is T typed) return typed;
            bool usesAn = SerializedType is Kind.XAnim or Kind.XModel or Kind.XModelSurfs or Kind.Fx or
                Kind.FxMap or Kind.ImpactFx or Kind.AddonMapEnts;
            string article = usesAn || SerializedType == Kind.Image ? "An" : "A";
            string noun = usesAn ? "an" : "a";
            throw new ArgumentException($"{article} {SerializedType} provider requires {noun} {typeof(T).Name} definition.", nameof(definition));
        }

        Plan = SerializedType switch
        {
            Kind.Fx => FxEffectDefLinkPlan.Freeze(Key, name, Require<FxEffectDefAsset>(), scope),
            Kind.FxMap => FxWorldLinkPlan.Freeze(Key, name, Require<FxWorldAsset>(), scope),
            Kind.ImpactFx => FxImpactTableLinkPlan.Freeze(Key, name, Require<FxImpactTableAsset>(), scope),
            Kind.Image => GfxImageLinkPlan.Freeze(Key, name, Require<GfxImageAsset>(), images, scope),
            Kind.VertexShader or Kind.PixelShader => MaterialShaderLinkPlan.Freeze(Key, name, Require<MaterialShaderAsset>(), scope),
            Kind.Techset => MaterialTechniqueSetLinkPlan.Freeze(Key, name, Require<MaterialTechniqueSetAsset>(), scope),
            Kind.Material => MaterialLinkPlan.Freeze(Key, name, Require<MaterialAsset>(), scope),
            Kind.LightDef => LightDefLinkPlan.Freeze(Key, name, Require<LightDefAsset>(), scope),
            Kind.XAnim => XAnimLinkPlan.Freeze(Key, name, Require<XAnimPartsAsset>(), scope),
            Kind.XModel => XModelLinkPlan.Freeze(Key, name, Require<XModelAsset>(), scope),
            Kind.XModelSurfs => XModelSurfsLinkPlan.Freeze(Key, name, Require<XModelSurfsAsset>(), scope),
            Kind.PhysPreset => PhysPresetLinkPlan.Freeze(Key, name, Require<PhysPresetAsset>(), scope),
            Kind.PhysCollmap => PhysCollmapLinkPlan.Freeze(Key, name, Require<PhysCollmapAsset>(), scope),
            Kind.Vehicle => VehicleLinkPlan.Freeze(Key, name, Require<VehicleDefAsset>(), scope),
            Kind.Weapon => WeaponLinkPlan.Freeze(Key, name, Require<Weapon>(), scope),
            Kind.Tracer => TracerLinkPlan.Freeze(Key, name, Require<TracerDefAsset>(), scope),
            Kind.Sound => SoundLinkPlan.Freeze(Key, name, Require<SoundAliasListAsset>(), scope),
            Kind.LoadedSound => LoadedSoundLinkPlan.Freeze(Key, name, Require<LoadedSound>(), scope),
            Kind.SndCurve => SndCurveLinkPlan.Freeze(Key, name, Require<SndCurve>(), scope),
            Kind.ColMapMp or Kind.ColMapSp => ClipMapLinkPlan.Freeze(Key, name, Require<ClipMapAsset>(), scope),
            Kind.ComMap => ComWorldLinkPlan.Freeze(Key, name, Require<ComWorldAsset>(), scope),
            Kind.GameMapMp => GameWorldMpLinkPlan.Freeze(Key, name, Require<GameWorldMpAsset>(), scope),
            Kind.GameMapSp => GameWorldSpLinkPlan.Freeze(Key, name, Require<GameWorldSpAsset>(), scope),
            Kind.GfxMap => GfxWorldLinkPlan.Freeze(Key, name, Require<GfxWorldAsset>(), scope),
            Kind.MapEnts => MapEntsLinkPlan.Freeze(Key, name, Require<MapEntsAsset>(), scope),
            Kind.AddonMapEnts => AddonMapEntsLinkPlan.Freeze(Key, name, Require<AddonMapEntsAsset>(), scope),
            Kind.Menu => MenuLinkPlan.Freeze(Key, name, Require<MenuDefAsset>(), scope),
            Kind.MenuFile => MenuFileLinkPlan.Freeze(Key, name, Require<MenuFileAsset>(), scope),
            Kind.Font => FontLinkPlan.Freeze(Key, name, Require<FontAsset>(), scope),
            Kind.LeaderboardDef => LeaderboardLinkPlan.Freeze(Key, name, Require<LeaderboardDefAsset>(), scope),
            Kind.Localize => LocalizeLinkPlan.Freeze(Key, name, Require<LocalizeAsset>(), scope),
            Kind.StringTable => StringTableLinkPlan.Freeze(Key, name, Require<StringTableAsset>(), scope),
            Kind.StructuredDataDef => StructuredDataLinkPlan.Freeze(Key, name, Require<StructuredDataDefSetAsset>(), scope),
            Kind.RawFile => RawFileLinkPlan.Freeze(Key, name, Require<RawFileAsset>(), scope, warningSink),
            _ => throw new NotSupportedException($"Canonical linking does not yet support {SerializedType} providers.")
        };
        if (!IsReferencePlaceholder) named = Names(definition);
    }

    public IReadOnlyList<(Kind Type, string Name, string Field)> CaptureDependencies(CancellationToken cancellationToken)
        => Capture(cancellationToken, dependency => (dependency.SerializedType, dependency.Key.NormalizedName, dependency.FieldPath), named);

    public IReadOnlyList<(Kind Type, string Name, string Field, bool HasExternalClaim)> CaptureNativeDependencies(
        CancellationToken cancellationToken)
        => Capture(cancellationToken, dependency => (dependency.SerializedType,
                dependency.Key.NormalizedName, dependency.FieldPath, dependency.ExternalSerializedName != null));

    IReadOnlyList<T> Capture<T>(CancellationToken token, Func<AssetDependency, T> project, List<T>? extra = null)
    {
        token.ThrowIfCancellationRequested();
        List<T> result = [];
        void Add(AssetDependency edge) => result.Add(project(edge));
        Plan.VisitReferences(Add, Add, _ => { }, cancellationToken: token);
        if (extra != null)
            foreach (var value in extra)
            {
                token.ThrowIfCancellationRequested();
                result.Add(value);
            }
        return result.AsReadOnly();
    }

    static List<(Kind, string, string)>? Names(BaseAsset asset)
    {
        List<(Kind, string, string)>? output = null;
        void Record(Kind kind, string? wire, string path)
        {
            if (string.IsNullOrWhiteSpace(wire)) return;
            try
            {
                var key = AssetKey.FromWireName(CanonicalAssetFamily.FromSerializedType(kind), wire);
                (output ??= []).Add((kind, key.NormalizedName, path));
            }
            catch (ArgumentException) { }
        }

        if (asset is Weapon weapon)
            Record(Kind.Weapon, weapon.Variant.AlternateWeaponName, "Weapon.Variant.AlternateWeaponName");
        else if (asset is VehicleDefAsset vehicle)
        {
            if (vehicle.Phys.PhysPreset is null) Record(Kind.PhysPreset, vehicle.Phys.PhysPresetName, "Vehicle.Phys.PhysPresetName");
            if (vehicle.TurretWeapon is null) Record(Kind.Weapon, vehicle.TurretWeaponName, "Vehicle.TurretWeaponName");
        }
        else if (asset is SoundAliasListAsset sounds)
        {
            for (int i = 0; i < sounds.Aliases.Count; ++i)
            {
                var alias = sounds.Aliases[i];
                Record(Kind.Sound, alias.SecondaryAliasName, $"Sound.Aliases[{i}].SecondaryAliasName");
                Record(Kind.Sound, alias.ChainAliasName, $"Sound.Aliases[{i}].ChainAliasName");
            }
        }
        else if (asset is FxEffectDefAsset fx)
        {
            for (int i = 0; i < fx.ElemDefs.Count; ++i)
            {
                var element = fx.ElemDefs[i];
                if (element.ElemType != FxElemType.Sound) continue;
                if (element.VisualCount <= 1)
                {
                    if (element.Visuals.Visual is FxSoundVisual sound)
                        Record(Kind.Sound, sound.SoundName, $"Fx.ElemDefs[{i}].Visuals.SoundName");
                }
                else
                    for (int j = 0; j < element.VisualArray.Count; ++j)
                        if (element.VisualArray[j].Visual is FxSoundVisual item)
                            Record(Kind.Sound, item.SoundName, $"Fx.ElemDefs[{i}].VisualArray[{j}].SoundName");
            }
        }
        return output;
    }
}
