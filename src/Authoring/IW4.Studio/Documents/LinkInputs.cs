using IW4.Game.Assets;
using IW4.Game.Assets.Image;
using IW4.Game.Database;
using IW4.Game.Database.Streaming;
using IW4.Game.Zone;
using IW4.Linker.Capture;
using IW4.Linker.Contracts;
using IW4.Linker.Plans;
using IW4.Loaders.Database;
using IW4.Runtime.Assets;
using IW4.Runtime.Database;
using static IW4.Runtime.Database.XAssetMaterializationDisposition;

namespace IW4.Studio.Documents;

// Freeze all-language header references without opening imagefile packages.
// The five native wire fields are preserved as read-only input.
internal sealed class LinkGfxImageStreamSource(DbHeader header)
{
    private readonly DbHeader source = header ?? throw new ArgumentNullException(nameof(header));

    public IReadOnlyList<ImageFileStreamLanguageReferences> Freeze(GfxImageAsset image)
    {
        ArgumentNullException.ThrowIfNull(image);
        int index = image.StreamImageIndex ?? -1;
        if (index < 0)
            throw new InvalidDataException($"Streamed GfxImage '{image.Name}' has no valid native stream index.");
        var sizes = GfxImageStreamData.ValidateProfileAndComputePartByteCounts(image.StreamData);
        if (!sizes.Any(size => size != 0))
            throw new InvalidDataException($"Streamed GfxImage '{image.Name}' has no stream payload bytes.");

        return Array.AsReadOnly(source.LanguageTables.Select(table =>
        {
            int start = checked(index * sizes.Length);
            int end = checked(start + sizes.Length);
            if (table.ImageStreamEntries.Length < end)
                throw new InvalidDataException(
                    $"Streamed GfxImage '{image.Name}' entries 0x{start:X}..0x{end:X} are outside language table 0x{table.LanguageMask:X}.");
            var parts = new ImageFileStreamReference[sizes.Length];
            for (int i = 0; i < sizes.Length; ++i)
                parts[i] = new(table.ImageStreamEntries[start + i], sizes[i]);
            return new ImageFileStreamLanguageReferences(table.LanguageMask, parts);
        }).ToArray());
    }
}

public static partial class LoadedZoneLinkExtensions
{
    public static ZoneObjectFile FreezeZoneObjectFile(this LoadedXZone zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var source = zone.Observation ?? throw new InvalidOperationException("This zone has no linkable capture.");
        return ZoneObjectObservationTranslator.Translate(source).ObjectFile;
    }

    // Rebuild ordered linker roots from XAsset rows. A packed alias row is
    // rejected instead of being given a new canonical root policy.
    public static IReadOnlyList<LinkRoot> FreezeLinkRoots(this LoadedXZone zone)
    {
        var rows = zone.XAssetList.Assets;
        var assets = zone.LoadedAssets;
        if (rows.Count != assets.Count)
            throw new InvalidDataException("Loaded XAsset rows and materialization results have different lengths.");

        var result = new LinkRoot[rows.Count];
        for (int i = 0; i < result.Length; ++i)
        {
            var row = rows[i];
            var item = assets[i];
            if (i != row.Index || i != item.Index)
                throw new InvalidDataException("Loaded XAsset rows do not retain exact serialized order.");

            var state = item.Materialization;
            LinkRootIntent intent = state.Disposition switch
            {
                Null => LinkRootIntent.Null,
                OpaqueNativeNoOp => LinkRootIntent.OpaqueNative,
                FullDefinition => LinkRootIntent.Owned,
                ResolvedReference or UnresolvedReference => LinkRootIntent.External,
                OffsetAlias => throw new NotSupportedException(
                    $"Stock-inline root policy does not permit packed XAsset row {i} ({row.Type})."),
                _ => throw new InvalidDataException($"XAsset row {i} has non-linkable disposition {state.Disposition}.")
            };

            string? name = null;
            AssetKey? key = null;
            if (intent is LinkRootIntent.Owned or LinkRootIntent.External)
            {
                var root = state.RootProvider ?? throw new InvalidDataException($"XAsset row {i} has no captured root provider.");
                name = DbLoadExecutionContext.NormalizeLoadedAssetName(root.OriginalName);
                key = AssetKey.FromWireName(CanonicalAssetFamily.FromSerializedType(row.Type), name);
            }
            result[i] = new($"xasset:{i}", row.Type, intent, key, name,
                intent == LinkRootIntent.OpaqueNative ? row.RawHeader : null);
        }
        return Array.AsReadOnly(result);
    }

    internal static string TargetProviderName(XAssetProviderContribution provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var wire = provider.Name;
        if (provider.IsReferencePlaceholder) wire = "," + wire;
        return DbLoadExecutionContext.NormalizeLoadedAssetName(wire);
    }

    internal static LinkAssetProviderSource CreateCapturedProviderSource(LoadedXZone zone, BaseAsset definition,
        BaseAsset importedDefinition, string? serializedName, LinkAssetProviderSourceDisposition disposition)
    {
        var observation = zone.Observation ?? throw new InvalidOperationException(
            $"Zone '{zone.SourceName}' was loaded without canonical linker capture.");
        var import = ZoneObjectObservationTranslator.Translate(observation);
        IReadOnlyList<ImageFileStreamLanguageReferences> streams = [];
        if (definition is GfxImageAsset image && image.StreamData.Any(part => part.HasStreamingData))
            streams = new LinkGfxImageStreamSource(zone.Header).Freeze(image);
        return new(definition, import.Resolver, streams, disposition, importedDefinition, serializedName: serializedName);
    }

    private static LinkAssetProviderSource Source(LoadedXZone zone, XAssetProviderContribution provider)
    {
        var name = TargetProviderName(provider);
        return CreateCapturedProviderSource(zone, provider.Asset, provider.Asset, name,
            name == provider.Asset.SerializedAssetName
                ? LinkAssetProviderSourceDisposition.PreserveImportedIdentity
                : LinkAssetProviderSourceDisposition.AuthoredDetached);
    }

    private static DbLoadedXZone Registration(DbLoadSession session, LoadedXZone targetZone)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(targetZone);
        if (!session.LoadHistory.Any(loaded => ReferenceEquals(targetZone, loaded)))
            throw new ArgumentException("The target zone was not loaded by this session.", nameof(targetZone));

        var context = targetZone.Context;
        var match = session.Runtime.Zones.SingleOrDefault(resident =>
            resident.Handle == context.ZoneOwner && ReferenceEquals(context, resident.Context));
        return match ?? throw new InvalidOperationException(
            $"Target zone '{targetZone.SourceName}' is not active in the runtime registry.");
    }

    internal static IReadOnlyList<XAssetProviderContribution> CaptureTargetProviders(
        this DbLoadSession session, LoadedXZone targetZone) =>
        Registration(session, targetZone).Contributions.ProviderContributions;

    private static LinkAssetPool TargetPool(LoadedXZone target, IEnumerable<XAssetProviderContribution> ordered)
        => new(ordered.Select(provider => Source(target, provider)), target.Context.Diagnostics.Warn);

    internal static LinkAssetPool PrepareTargetProviders(this LoadedXZone targetZone,
        IReadOnlyList<XAssetProviderContribution> providers)
    {
        ArgumentNullException.ThrowIfNull(targetZone);
        ArgumentNullException.ThrowIfNull(providers);
        foreach (var provider in providers)
            if (provider == null || provider.Owner != targetZone.Context.ZoneOwner)
                throw new ArgumentException("Target provider occurrences must belong to the loaded target zone.", nameof(providers));
        return TargetPool(targetZone, providers);
    }

    public static LinkAssetPool FreezeLinkAssetPool(this DbLoadSession session) => Snapshot(session, null, true);
    public static LinkAssetPool FreezeLinkAssetPool(this DbLoadSession session, LoadedXZone targetZone) =>
        Snapshot(session, targetZone, false);

    private static LinkAssetPool Snapshot(DbLoadSession session, LoadedXZone? zone, bool all)
    {
        ArgumentNullException.ThrowIfNull(session);
        var version = session.AssetPool.Revision;
        void Check(string stage)
        {
            if (version != session.AssetPool.Revision)
                throw new InvalidOperationException($"The runtime XAssetPool changed while {stage}.");
        }
        IEnumerable<XAssetProviderContribution> Contributions() =>
            session.AssetPool.Slots.SelectMany(slot => slot.Providers);

        if (!all)
        {
            var owner = Registration(session, zone!).Handle;
            var pool = TargetPool(zone!, Contributions().Where(provider => provider.Owner == owner).OrderBy(provider => provider.RegistrationSequence));
            Check("target-prioritized providers were being frozen");
            return pool;
        }

        var zones = session.LoadHistory.Where(loaded => !loaded.Context.ZoneOwner.IsNone).ToDictionary(loaded => loaded.Context.ZoneOwner);
        var ordered = Contributions().OrderBy(provider => provider.RegistrationSequence).ToArray();
        Check("its provider order was being captured");
        var snapshot = new LinkAssetPool(Array.ConvertAll(ordered, provider =>
        {
            if (provider.Owner.IsNone)
                throw new NotSupportedException(
                    $"Runtime provider {provider.Id} has no zone capture. Pass authored BaseAsset definitions directly as LinkAssetProviderSource values.");
            if (!zones.TryGetValue(provider.Owner, out var loaded))
                throw new InvalidOperationException(
                    $"Runtime provider {provider.Id} belongs to zone {provider.Owner}, but this load session has no matching captured LoadedXZone.");
            return Source(loaded, provider);
        }));
        Check("its providers were being frozen");
        return snapshot;
    }
}
