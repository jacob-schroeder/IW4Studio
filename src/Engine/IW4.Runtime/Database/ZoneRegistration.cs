using IW4.Game.Assets;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;
using IW4.Runtime.Assets;
using IW4.Runtime.Strings;

namespace IW4.Runtime.Database;

public readonly record struct DbZoneHandle
{
    internal DbZoneHandle(long value) =>
        Value = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));

    public long Value { get; }
    public bool IsNone => Value is 0;
    public override string ToString() => Value > 0 ? $"ZONE:{Value}" : "ZONE:none";
}

public sealed record DbLoadedXZone(DbZoneHandle Handle, XZone Zone,
    IDbZoneLoadRuntimeContext Context, DbZoneContributions Contributions);

public sealed record DbZoneRetirementResult(IReadOnlyList<DbLoadedXZone> RetiredZones);

// Publish this immutable ownership ledger only after DB_PostLoadXZone succeeds.
public sealed class DbZoneContributions
{
    public DbZoneHandle Zone { get; }
    public IReadOnlyList<XAssetProviderId> AssetProviders { get; }
    public IReadOnlyList<XAssetProviderContribution> ProviderContributions { get; }
    public IReadOnlyList<ScriptStringHandle> ScriptStrings { get; }

    public DbZoneContributions(DbZoneHandle zone, IEnumerable<XAssetProviderId> assetProviders,
        IEnumerable<ScriptStringHandle> scriptStrings)
    {
        Zone = Check(zone, assetProviders, scriptStrings);
        AssetProviders = Unique(assetProviders);
        ProviderContributions = [];
        ScriptStrings = Unique(scriptStrings);
    }

    internal DbZoneContributions(DbZoneHandle zone, IReadOnlyCollection<XAssetProviderContribution> assetProviders,
        IEnumerable<ScriptStringHandle> scriptStrings)
    {
        Zone = Check(zone, assetProviders, scriptStrings);
        var all = assetProviders.ToArray();
        var seen = new HashSet<XAssetProviderId>();
        var ids = new XAssetProviderId[all.Length];
        for (int i = 0; i < all.Length; i++)
        {
            var item = all[i];
            if (item is null || item.Owner != zone || !seen.Add(item.Id))
                throw new InvalidDataException("An XZone contribution ledger contains a foreign, null, or duplicate asset provider.");
            ids[i] = item.Id;
        }
        ProviderContributions = Array.AsReadOnly(all);
        AssetProviders = Array.AsReadOnly(ids);
        ScriptStrings = Unique(scriptStrings);
    }

    static IReadOnlyList<T> Unique<T>(IEnumerable<T> items) => Array.AsReadOnly(items.Distinct().ToArray());

    static DbZoneHandle Check(DbZoneHandle zone, object assetProviders, object scriptStrings)
    {
        if (zone.IsNone) throw new ArgumentOutOfRangeException(nameof(zone));
        ArgumentNullException.ThrowIfNull(assetProviders);
        ArgumentNullException.ThrowIfNull(scriptStrings);
        return zone;
    }
}

internal sealed class DbZoneContributionBuilder
{
    readonly OrderedDictionary<XAssetProviderId, XAssetProviderContribution> providers = [];
    readonly OrderedDictionary<ScriptStringHandle, byte> claims = [];
    bool published;

    public DbZoneHandle Zone { get; }
    public DbZoneContributionBuilder(DbZoneHandle zone) =>
        Zone = zone.IsNone ? throw new ArgumentOutOfRangeException(nameof(zone)) : zone;

    void CheckOpen()
    {
        if (published) throw new InvalidOperationException("The XZone contribution ledger has already been published.");
    }

    public void Add(XAssetProviderContribution provider)
    {
        CheckOpen();
        ArgumentNullException.ThrowIfNull(provider);
        if (Zone != provider.Owner)
            throw new InvalidDataException($"Provider {provider.Id} is owned by {provider.Owner}, not contribution zone {Zone}.");
        providers.TryAdd(provider.Id, provider);
    }

    public void Add(ScriptStringHandle scriptString)
    {
        CheckOpen();
        if (!scriptString.IsNull) claims.TryAdd(scriptString, (byte)0);
    }

    public DbZoneContributions Freeze()
    {
        CheckOpen();
        published = true;
        // The published ledger owns the ordered snapshot. Keeping a second set of
        // references here would pin retired providers through the load context.
        var contributions = new DbZoneContributions(Zone, providers.Values, claims.Keys);
        providers.Clear();
        providers.TrimExcess();
        claims.Clear();
        claims.TrimExcess();
        return contributions;
    }
}

// This managed session coordinates process-wide assets and strings with one zone contribution ledger.
public sealed class XAssetLoadSession
{
    readonly IXAssetProviderRegistrationSink sink;
    DbZoneContributionBuilder? ledger;
    public XAssetPool AssetPool { get; }
    public ScriptStringTable ScriptStrings { get; }
    public ZoneScriptStringTable ZoneScriptStrings { get; } = new();
    public DbZoneHandle ZoneOwner => ledger?.Zone ?? default;

    public XAssetLoadSession(XAssetPool assetPool, ScriptStringTable scriptStrings,
        IXAssetProviderRegistrationSink registrationSink)
    {
        ArgumentNullException.ThrowIfNull(assetPool);
        ArgumentNullException.ThrowIfNull(scriptStrings);
        ArgumentNullException.ThrowIfNull(registrationSink);
        (AssetPool, ScriptStrings, sink) = (assetPool, scriptStrings, registrationSink);
    }

    internal void BindZoneOwner(DbZoneHandle zone)
    {
        if (zone.IsNone) throw new ArgumentOutOfRangeException(nameof(zone));
        if (ledger != null)
            throw new InvalidOperationException("The XAsset load session already has an XZone contribution owner.");
        ledger = new(zone);
    }

    internal DbZoneContributions FreezeZoneContributions() =>
        ledger?.Freeze() ?? throw new InvalidOperationException("The XAsset load session has no XZone contribution owner.");

    public ScriptStringTableEntry InternZoneString(string text, ScriptStringUser user = ScriptStringUser.XZone)
    {
        if (ledger is null) return ScriptStrings.Intern(text, user);
        var result = ScriptStrings.Intern(text, user, ledger.Zone);
        ledger.Add(result.Handle);
        return result;
    }

    public XAssetPoolEntry RegisterAsset(XAssetType assetType, string name, BaseAsset asset,
        XBlockAddress stagingAddress, ReadOnlySpan<byte> headerBytes, out bool added,
        IXAssetSourceMemory? sourceBlocks = null, ReadOnlySpan<byte> nativePoolCopyBytes = default,
        int? nativePoolCopyCapturedLength = null) =>
        RegisterAsset(assetType, name, asset, stagingAddress, headerBytes, out added, out _,
            sourceBlocks, nativePoolCopyBytes, nativePoolCopyCapturedLength);

    public XAssetPoolEntry RegisterAsset(XAssetType assetType, string name, BaseAsset asset,
        XBlockAddress stagingAddress, ReadOnlySpan<byte> headerBytes, out bool added,
        out XAssetProviderId providerId, IXAssetSourceMemory? sourceBlocks = null,
        ReadOnlySpan<byte> nativePoolCopyBytes = default, int? nativePoolCopyCapturedLength = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(asset);
        if (!string.IsNullOrWhiteSpace(name)) InternZoneString(XAssetPool.CanonicalizeName(name));

        var owner = ledger;
        var result = AssetPool.DB_AddXAsset(assetType, name, asset, stagingAddress, headerBytes,
            owner?.Zone ?? default, out added, out providerId, sourceBlocks, nativePoolCopyBytes, nativePoolCopyCapturedLength);
        if (owner != null)
        {
            owner.Add(AssetPool.GetProvider(result.Address, providerId));
            sink.RegisterProvider(AssetPool, result.Address, providerId);
        }
        return result;
    }
}
