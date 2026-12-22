using IW4.Game.Assets;
using IW4.Game.Zone;
using IW4.Runtime.Database;
using IW4.Runtime.Assets.Lifecycle;
using Provider = IW4.Runtime.Assets.XAssetProviderContribution;
using static IW4.Runtime.Assets.XAssetStableIdentity;

namespace IW4.Runtime.Assets;

// Lookup identity keeps the canonical family and normalized name while callers retain the original
// spelling separately.
public readonly record struct XAssetStableIdentity
{
    public XAssetType SerializedType { get; }
    public XAssetType CanonicalFamily { get; }
    public string NormalizedName { get; }

    public XAssetStableIdentity(XAssetType serializedType, XAssetType canonicalFamily, string originalName)
    {
        ArgumentNullException.ThrowIfNull(originalName);
        (SerializedType, CanonicalFamily, NormalizedName) =
            (serializedType, canonicalFamily, NormalizeLookupName(originalName));
    }

    public static bool IsReferenceName(string name) => name?.StartsWith(',') == true;

    public static string GetLookupSpelling(string name) =>
        name is null ? throw new ArgumentNullException(nameof(name)) :
        IsReferenceName(name) ? name.Substring(1) : name;

    public static string NormalizeLookupName(string name) =>
        GetLookupSpelling(name).ToLowerInvariant().Replace('\\', '/');
}

internal sealed class XAssetIdentityComparer : IEqualityComparer<(XAssetType Type, string Name)>
{
    public bool Equals((XAssetType Type, string Name) x, (XAssetType Type, string Name) y) => x == y;
    public int GetHashCode((XAssetType Type, string Name) obj) =>
        HashCode.Combine(obj.Item1, StringComparer.Ordinal.GetHashCode(obj.Item2));
}

public readonly record struct XAssetProviderId
{
    public long Value { get; }
    internal XAssetProviderId(long value) =>
        Value = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    public bool IsNone => Value is 0;
    public override string ToString() => "PROVIDER:" + (IsNone ? "none" : Value.ToString());
}

public sealed record XAssetProviderContribution(XAssetProviderId Id, DbZoneHandle Owner, long RegistrationSequence,
    XAssetType AssetType, string Name, BaseAsset Asset, XBlockAddress StagingAddress, byte[] HeaderBytes,
    byte[] NativePoolCopyBytes, int NativePoolCopyCapturedLength, bool IsReferencePlaceholder, IXAssetSourceMemory? SourceBlocks);

// NativePoolCopyBytes spans the full native copy. Only the first NativePoolCopyCapturedLength
// bytes came from staging memory.
public sealed record XAssetPoolEntry(XAssetPoolAddress Address, XAssetType AssetType, string Name, BaseAsset Asset,
    XBlockAddress StagingAddress, byte[] HeaderBytes, bool IsReferencePlaceholder = false, IXAssetSourceMemory? SourceBlocks = null)
{
    public byte[] NativePoolCopyBytes { get; init; } = HeaderBytes;
    public int NativePoolCopyCapturedLength { get; init; } = HeaderBytes.Length;
}

// A canonical identity keeps one stable slot and an ordered chain of zone-owned providers.
public sealed class XAssetSlot
{
    readonly List<Provider> chain;
    XAssetCanonicalProjection head;

    public XAssetPoolAddress Address { get; }
    public XAssetType AssetType { get; }
    public string Name { get; }
    public IReadOnlyList<Provider> Providers { get; }
    public Provider ActiveProvider => Choose(chain) ??
        throw new InvalidOperationException($"XAsset slot {Address} has no providers.");
    public BaseAsset CanonicalAsset => head.Asset;

    internal XAssetSlot(XAssetPoolAddress address, XAssetType assetType, string name,
        IEnumerable<Provider> providers, XAssetCanonicalProjection? projection = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(name);
        (Name, Address, AssetType) = (name, address, assetType);
        chain = [..providers];
        if (chain.Count is 0)
            throw new ArgumentException("An XAsset slot requires at least one provider.", nameof(providers));
        Providers = chain.AsReadOnly();
        head = projection ?? XAssetCanonicalProjection.FromProvider(ActiveProvider);
    }

    internal static Provider? Choose(IEnumerable<Provider> candidates)
    {
        Provider? first = null;
        foreach (var provider in candidates)
        {
            if (!provider.IsReferencePlaceholder) return provider;
            first ??= provider;
        }
        return first;
    }

    internal XAssetSlot Clone() => new(Address, AssetType, Name, chain, head.Clone());

    internal void AddProvider(Provider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (AssetType != provider.AssetType || NormalizeLookupName(Name) != NormalizeLookupName(provider.Name))
            throw new InvalidOperationException($"Provider {provider.Id} identity {provider.AssetType} '{provider.Name}' does not match slot {AssetType} '{Name}'.");
        var before = ActiveProvider;
        chain.Add(provider);
        if (before.Id != ActiveProvider.Id) CopyActiveProviderToProjection();
    }

    internal IReadOnlyList<Provider> RemoveProviders(DbZoneHandle owner)
    {
        if (owner.IsNone) throw new ArgumentOutOfRangeException(nameof(owner));
        var retired = chain.FindAll(provider => provider.Owner == owner);
        if (retired.Count == 0) return [];
        chain.RemoveAll(provider => provider.Owner == owner);
        return retired.AsReadOnly();
    }

    internal void CopyActiveProviderToProjection() => head = XAssetCanonicalProjection.FromProvider(ActiveProvider);
    internal void KeepImageDestinationWithSourceName() =>
        head = head.KeepImageDestinationWithSourceName(ActiveProvider, Address);

    internal XAssetPoolEntry ToActiveEntry()
    {
        var current = ActiveProvider;
        return new(Address, AssetType, Name, head.Asset, current.StagingAddress, head.HeaderBytes,
            current.IsReferencePlaceholder, head.SourceBlocks)
        {
            NativePoolCopyCapturedLength = head.NativePoolCopyCapturedLength, NativePoolCopyBytes = head.NativePoolCopyBytes
        };
    }
}

// The process-wide pool retains stable slot addresses while providers can be replaced or retired.
public sealed partial class XAssetPool
{
    Dictionary<(XAssetType, string), XAssetSlot> names = new(new XAssetIdentityComparer());
    Dictionary<int, XAssetSlot> pointers = [];
    uint cursor;
    int ordinal;
    long nextId = 1, sequence = 1, revision;

    // Captured frames use this revision to detect canonical provider replacement.
    public long Revision => revision;
    IEnumerable<XAssetSlot> Ordered => pointers.Values.OrderBy(slot => slot.Address.Slot);
    public IReadOnlyCollection<XAssetPoolEntry> Entries => Array.AsReadOnly(Ordered.Select(slot => slot.ToActiveEntry()).ToArray());
    public IReadOnlyCollection<XAssetSlot> Slots => Array.AsReadOnly(Ordered.ToArray());

    public static bool IsReferenceName(string name) => XAssetStableIdentity.IsReferenceName(name);
    public static string CanonicalizeName(string name) => GetLookupSpelling(name);

    public XAssetPoolEntry DB_AddXAsset(XAssetType assetType, string name, BaseAsset asset, XBlockAddress stagingAddress,
        ReadOnlySpan<byte> headerBytes, out bool added, IXAssetSourceMemory? sourceBlocks = null,
        ReadOnlySpan<byte> nativePoolCopyBytes = default, int? nativePoolCopyCapturedLength = null) =>
        DB_AddXAsset(assetType, name, asset, stagingAddress, headerBytes, default, out added, out _,
            sourceBlocks, nativePoolCopyBytes, nativePoolCopyCapturedLength);

    public XAssetPoolEntry DB_AddXAsset(XAssetType assetType, string name, BaseAsset asset, XBlockAddress stagingAddress,
        ReadOnlySpan<byte> headerBytes, DbZoneHandle owner, out bool added, out XAssetProviderId providerId,
        IXAssetSourceMemory? sourceBlocks = null, ReadOnlySpan<byte> nativePoolCopyBytes = default,
        int? nativePoolCopyCapturedLength = null)
    {
        ArgumentNullException.ThrowIfNull(asset);
        string spelling = CanonicalizeName(name);
        var key = (assetType, NormalizeLookupName(spelling));
        byte[] root = headerBytes.ToArray(), window = nativePoolCopyBytes.IsEmpty ? root : nativePoolCopyBytes.ToArray();
        int length = nativePoolCopyCapturedLength ?? window.Length;
        if (length < 0 || length > window.Length)
            throw new ArgumentOutOfRangeException("requestedLength", length, $"Captured native pool bytes must be within 0..0x{window.Length:X}.");

        var slot = names.GetValueOrDefault(key);
        uint start = (cursor + 3) & ~3u;
        var address = slot?.Address ?? Allocate(assetType, start);
        providerId = new(nextId++);
        var incoming = new Provider(providerId, owner, sequence++, assetType, spelling, asset, stagingAddress,
            root, window, length, IsReferenceName(name), sourceBlocks);
        transaction?.TrackRuntimeAddress(asset, asset.RuntimeAddress);
        journal?.Track(asset, asset.RuntimeAddress);
        asset.SetCanonicalRuntimeAddress(address);
        if (slot is null)
        {
            slot = new(address, assetType, spelling, [incoming]);
            names.Add(key, slot);
            pointers.Add(address.RawValue, slot);
            cursor = checked(start + (uint)Math.Max(4, window.Length));
            added = true;
        }
        else
        {
            var previous = slot.ActiveProvider.Id;
            slot.AddProvider(incoming);
            added = slot.ActiveProvider.Id != previous;
        }
        ++revision;
        return slot.ToActiveEntry();
    }

    XAssetPoolAddress Allocate(XAssetType type, uint offset)
    {
        uint raw = checked(offset + 0x80010000u);
        if (raw is 0 or >= 0xfffffffeu)
            throw new InvalidOperationException("Synthetic XAsset-pool pointer collided with a pointer sentinel.");
        return new(type, ordinal++, unchecked((int)raw));
    }

    XAssetSlot? Lookup(int pointer, XAssetType type) =>
        pointers.TryGetValue(pointer, out var slot) && slot.AssetType == type ? slot : null;

    public bool TryGetSlot(XAssetPoolAddress address, out XAssetSlot? slot)
    {
        slot = pointers.GetValueOrDefault(address.RawValue);
        if (slot?.Address == address) return true;
        slot = null;
        return false;
    }

    internal Provider GetProvider(XAssetPoolAddress address, XAssetProviderId providerId) =>
        TryGetSlot(address, out var slot)
            ? slot!.Providers.SingleOrDefault(provider => provider.Id == providerId) ??
                throw new InvalidDataException($"XAsset pool slot {address} has no provider {providerId}.")
            : throw new InvalidDataException($"XAsset pool address {address} has no registered slot.");

    public bool TryGetEntry(BaseAsset asset, out XAssetPoolEntry entry)
    {
        ArgumentNullException.ThrowIfNull(asset);
        entry = (asset.RuntimeAddress?.AssetPoolAddress is {} addr
            ? Lookup(addr.RawValue, addr.AssetType)?.ToActiveEntry() : null)!;
        return entry != null;
    }

    public bool TryResolve(int rawPointer, out XAssetPoolEntry entry)
    {
        entry = pointers.GetValueOrDefault(rawPointer)?.ToActiveEntry()!;
        return entry != null;
    }

    public bool TryResolve<TAsset>(int rawPointer, XAssetType expectedType, out TAsset? asset) where TAsset : BaseAsset =>
        (asset = Lookup(rawPointer, expectedType)?.CanonicalAsset as TAsset) is not null;

    public bool TryResolve<TAsset>(XAssetType expectedType, string name, out TAsset? asset) where TAsset : BaseAsset =>
        (asset = names.GetValueOrDefault((expectedType, NormalizeLookupName(CanonicalizeName(name))))?.CanonicalAsset as TAsset) is not null;

    public bool TryResolve<TAsset>(XAssetHandle<TAsset> handle, out TAsset? asset) where TAsset : BaseAsset
    {
        asset = !handle.IsNone && TryGetSlot(handle.Address, out var slot) ? slot!.CanonicalAsset as TAsset : null;
        return asset is not null;
    }

    public TAsset Resolve<TAsset>(XAssetHandle<TAsset> handle) where TAsset : BaseAsset =>
        TryResolve(handle, out var current) ? current! :
            throw new KeyNotFoundException($"Canonical XAsset handle {handle} has no active compatible provider.");

    static XAssetPoolAddress AddressOf<T>(T asset) where T : BaseAsset
    {
        ArgumentNullException.ThrowIfNull(asset);
        return asset.RuntimeAddress?.AssetPoolAddress ??
            throw new InvalidOperationException($"{typeof(T).Name} has no canonical XAsset slot identity.");
    }

    public XAssetHandle<TAsset> CreateHandle<TAsset>(TAsset asset) where TAsset : BaseAsset
    {
        var address = AddressOf(asset);
        if (Lookup(address.RawValue, address.AssetType)?.Providers.Any(provider => ReferenceEquals(asset, provider.Asset)) != true)
            throw new InvalidOperationException($"{typeof(TAsset).Name} points at {address}, but is not a provider of that canonical slot.");
        return new(address);
    }

    public TAsset ResolveCurrent<TAsset>(TAsset asset) where TAsset : BaseAsset
    {
        var address = AddressOf(asset);
        return Lookup(address.RawValue, address.AssetType)?.CanonicalAsset as TAsset ??
            throw new InvalidOperationException($"Canonical XAsset slot {address} no longer has a compatible active provider.");
    }
}
