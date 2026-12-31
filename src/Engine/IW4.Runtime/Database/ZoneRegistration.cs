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

    internal DbZoneContributions(DbZoneHandle zone,
        OrderedDictionary<XAssetProviderId, XAssetProviderContribution> providers,
        OrderedDictionary<ScriptStringHandle, byte> claims)
    {
        Zone = Check(zone, providers, claims);
        // The builder checks ownership and uniqueness when inserting each provider.
        ProviderContributions = Array.AsReadOnly(providers.Values.ToArray());
        AssetProviders = Array.AsReadOnly(providers.Keys.ToArray());
        ScriptStrings = Array.AsReadOnly(claims.Keys.ToArray());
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
        if (!providers.TryAdd(provider.Id, provider))
            throw new InvalidDataException($"Provider {provider.Id} was added more than once to contribution zone {Zone}.");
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
        var contributions = new DbZoneContributions(Zone, providers, claims);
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

    internal XAssetPoolEntry RegisterAsset(XAssetType assetType, string name, BaseAsset asset,
        XBlockAddress stagingAddress, ReadOnlySpan<byte> headerBytes, out bool added,
        out XAssetProviderContribution incoming, out XAssetProviderId activeProviderId,
        IXAssetSourceMemory? sourceBlocks = null,
        ReadOnlySpan<byte> nativePoolCopyBytes = default, int? nativePoolCopyCapturedLength = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(asset);
        var spelling = XAssetPool.CanonicalizeName(name);
        if (!string.IsNullOrWhiteSpace(name)) InternZoneString(spelling);

        var owner = ledger;
        var result = AssetPool.DB_AddXAsset(assetType, name, spelling, asset, stagingAddress, headerBytes,
            owner?.Zone ?? default, out added, out incoming, out var slot, out activeProviderId,
            sourceBlocks, nativePoolCopyBytes, nativePoolCopyCapturedLength);
        if (owner != null)
        {
            owner.Add(incoming);
            long revision = AssetPool.Revision;
            sink.RegisterProvider(slot, incoming, activeProviderId);
            if (AssetPool.Revision != revision)
            {
                // A reentrant lifecycle callback can retire or promote a provider.
                if (!AssetPool.TryGetSlot(slot.Address, out var current) || current is null ||
                    !current.Providers.Contains(incoming, ReferenceEqualityComparer.Instance))
                    throw new InvalidDataException($"Registration callback removed provider {incoming.Id} from slot {slot.Address}.");
                activeProviderId = current.ActiveProvider.Id;
            }
        }
        return result;
    }
}
