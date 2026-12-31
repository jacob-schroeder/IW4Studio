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
    XAssetType AssetType, string Name, BaseAsset Asset, XBlockAddress StagingAddress, ReadOnlyMemory<byte> HeaderBytes,
    ReadOnlyMemory<byte> NativePoolCopyBytes, int NativePoolCopyCapturedLength, bool IsReferencePlaceholder,
    IXAssetSourceMemory? SourceBlocks);

// NativePoolCopyBytes spans the full native copy. Only the first NativePoolCopyCapturedLength
// bytes came from staging memory.
public sealed record XAssetPoolEntry(XAssetPoolAddress Address, XAssetType AssetType, string Name, BaseAsset Asset,
    XBlockAddress StagingAddress, ReadOnlyMemory<byte> HeaderBytes, bool IsReferencePlaceholder = false,
    IXAssetSourceMemory? SourceBlocks = null)
{
    public ReadOnlyMemory<byte> NativePoolCopyBytes { get; init; } = HeaderBytes;
    public int NativePoolCopyCapturedLength { get; init; } = HeaderBytes.Length;
}

// A canonical identity keeps one stable slot and an ordered chain of zone-owned providers.
public sealed class XAssetSlot
{
    XAssetCanonicalProjection head;

    public XAssetPoolAddress Address { get; }
    public XAssetType AssetType { get; }
    public string Name { get; }
    public IReadOnlyList<Provider> Providers { get; private set; }
    public Provider ActiveProvider => Choose() ??
        throw new InvalidOperationException($"XAsset slot {Address} has no providers.");
    public BaseAsset CanonicalAsset => head.Asset;
    internal IXAssetSourceMemory? SourceBlocks => head.SourceBlocks;
    internal ReadOnlySpan<byte> HeaderSpan => head.HeaderBytes.Span;

    internal XAssetSlot(XAssetPoolAddress address, XAssetType assetType, string name, Provider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(name);
        (Name, Address, AssetType) = (name, address, assetType);
        Providers = [provider];
        head = XAssetCanonicalProjection.FromProvider(provider);
    }

    internal Provider? Choose(DbZoneHandle? excluding = null)
    {
        Provider? first = null;
        for (int i = 0; i < Providers.Count; i++)
        {
            var provider = Providers[i];
            if (provider.Owner == excluding) continue;
            if (!provider.IsReferencePlaceholder) return provider;
            first ??= provider;
        }
        return first;
    }

    // Changes replace the provider sequence or projection, so rollback can share both.
    internal XAssetSlot Clone() => (XAssetSlot)MemberwiseClone();

    internal void AddProvider(Provider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (AssetType != provider.AssetType || NormalizeLookupName(Name) != NormalizeLookupName(provider.Name))
            throw new InvalidOperationException($"Provider {provider.Id} identity {provider.AssetType} '{provider.Name}' does not match slot {AssetType} '{Name}'.");
        var before = ActiveProvider;
        Providers = [.. Providers, provider];
        if (before.Id != ActiveProvider.Id) CopyActiveProviderToProjection();
    }

    internal void RemoveProviders(DbZoneHandle owner)
    {
        if (owner.IsNone) throw new ArgumentOutOfRangeException(nameof(owner));
        if (Providers.Count == 1 && Providers[0].Owner == owner) Providers = [];
        else Providers = [.. Providers.Where(provider => provider.Owner != owner)];
    }

    internal void CopyActiveProviderToProjection() => head = XAssetCanonicalProjection.FromProvider(ActiveProvider);
    internal void KeepImageDestinationWithSourceName() =>
        head = head.KeepImageDestinationWithSourceName(ActiveProvider, Address);
    internal void WriteHeader(int offset, ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> nativeBytes) =>
        head = head.WithHeaderWrite(offset, bytes, nativeBytes);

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
    readonly Dictionary<(XAssetType, string), XAssetSlot> names = new(new XAssetIdentityComparer());
    readonly Dictionary<int, XAssetSlot> pointers = [];
    readonly List<XAssetSlot> bindings = [];
    readonly List<XAssetSlot> vertexShaders = [];
    uint cursor;
    int ordinal;
    long nextId = 1, sequence = 1, revision;

    // Captured frames use this revision to detect canonical provider replacement.
    public long Revision => revision;
    IEnumerable<XAssetSlot> Ordered => pointers.Values.OrderBy(slot => slot.Address.Slot);
    public IReadOnlyCollection<XAssetPoolEntry> Entries => Array.AsReadOnly(Ordered.Select(slot => slot.ToActiveEntry()).ToArray());
    public IReadOnlyCollection<XAssetSlot> Slots => Array.AsReadOnly(Ordered.ToArray());

    // New slots are allocated in ascending order. A promotion keeps the same
    // slot, so both views follow the canonical providers without recounting on writes.
    void IndexSlot(XAssetSlot slot)
    {
        pointers.Add(slot.Address.RawValue, slot);
        if (slot.AssetType is XAssetType.Material or XAssetType.GfxMap) bindings.Add(slot);
        else if (slot.AssetType == XAssetType.VertexShader) vertexShaders.Add(slot);
    }

    internal int CountFullVertexShaderProviders()
    {
        int count = 0;
        foreach (var slot in vertexShaders)
        {
            var providers = slot.Providers;
            for (int i = 0; i < providers.Count; i++)
                if (!providers[i].IsReferencePlaceholder) count++;
        }
        return count;
    }

    internal IReadOnlyCollection<XAssetPoolEntry> CaptureBindingEntries() =>
        Array.AsReadOnly(bindings.Select(slot => slot.ToActiveEntry()).ToArray());

    internal void WriteCanonicalHeader(XAssetPoolAddress address, int offset, ReadOnlySpan<byte> bytes,
        ReadOnlySpan<byte> nativeBytes = default)
    {
        if (!TryGetSlot(address, out var slot) || slot == null)
            throw new InvalidDataException($"XAsset pool address {address} has no registered slot.");
        slot.WriteHeader(offset, bytes, nativeBytes);
    }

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
        byte[] root = headerBytes.ToArray();
        byte[] window = nativePoolCopyBytes.IsEmpty || nativePoolCopyBytes.SequenceEqual(root)
            ? root : nativePoolCopyBytes.ToArray();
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
            slot = new(address, assetType, spelling, incoming);
            names.Add(key, slot);
            IndexSlot(slot);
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

    public TAsset ResolveCurrent<TAsset>(TAsset asset) where TAsset : BaseAsset
    {
        var address = AddressOf(asset);
        return Lookup(address.RawValue, address.AssetType)?.CanonicalAsset as TAsset ??
            throw new InvalidOperationException($"Canonical XAsset slot {address} no longer has a compatible active provider.");
    }
}
