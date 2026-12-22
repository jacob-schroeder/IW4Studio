using IW4.Game.Assets;
using IW4.Game.Zone;

namespace IW4.Linker.Contracts;

// Several serialized XAsset types can share one logical asset family.
public readonly record struct CanonicalAssetFamily
{
    readonly bool constructed;
    public XAssetType Type { get; }

    public CanonicalAssetFamily(XAssetType type)
    {
        constructed = XAssetTypeFamilyCatalog.IsCanonicalFamily(type);
        if (!constructed)
            throw new ArgumentException($"{type} is a serialized alias, not a canonical asset family.", nameof(type));
        Type = type;
    }

    public static CanonicalAssetFamily FromSerializedType(XAssetType serializedType)
        => new(XAssetTypeFamilyCatalog.GetCanonicalFamily(serializedType));

    internal bool IsValid => constructed && Enum.IsDefined(Type) && XAssetTypeFamilyCatalog.IsCanonicalFamily(Type);
    public override string ToString() => $"{Type}";
}

public readonly record struct AssetKey
{
    public CanonicalAssetFamily Family { get; }
    public string NormalizedName { get; }

    // Stock IW4 uses the exact empty key for the per-zone ImpactFx table.
    // The separately named default table remains a distinct asset.
    internal static bool AllowsEmptyWireName(CanonicalAssetFamily family)
        => family is { Type: XAssetType.ImpactFx, IsValid: true };

    static string? Error(CanonicalAssetFamily family, string? name) => name switch
    {
        "" when AllowsEmptyWireName(family) => null,
        _ when string.IsNullOrWhiteSpace(name) => "Asset name cannot be null or whitespace.",
        [',', ..] => "Asset name cannot include the leading comma used by wire syntax.",
        string text when text.Contains('\0') => "Asset name cannot contain NUL.",
        string text when text.Trim() != text => "Asset name cannot contain leading or trailing whitespace.",
        _ => null
    };

    static string Normalize(string name) => name.Replace('\\', '/').ToLowerInvariant();

    internal bool IsValid => Family.IsValid && Error(Family, NormalizedName) == null &&
        Normalize(NormalizedName) == NormalizedName;

    public AssetKey(CanonicalAssetFamily family, string normalizedName)
    {
        Family = family.IsValid ? family :
            throw new ArgumentException("Asset family must be constructed and valid.", nameof(family));
        NormalizedName = Error(family, normalizedName) is string issue
            ? throw new ArgumentException(issue, nameof(normalizedName))
            : Normalize(normalizedName);
    }

    public static AssetKey FromDefinition(BaseAsset definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var name = definition.SerializedAssetName ??
            throw new ArgumentException("Asset definition has no serialized name.", nameof(definition));
        return FromWireName(CanonicalAssetFamily.FromSerializedType(definition.SerializedAssetType), name);
    }

    public static AssetKey FromWireName(CanonicalAssetFamily family, string wireName)
    {
        ArgumentNullException.ThrowIfNull(wireName);
        return new(family, wireName.StartsWith(',') ? wireName[1..] : wireName);
    }

    public override string ToString() => string.Concat(Family.ToString(), ":", NormalizedName);
}

public enum LinkRootIntent { Owned, External, Null, OpaqueNative }

// Preserves each root's wire identity independently of provider lookup identity.
public sealed record LinkRoot
{
    public string EntryId { get; }
    public XAssetType SerializedType { get; }
    public LinkRootIntent Intent { get; }
    public AssetKey? Asset { get; }
    public string? OriginalSerializedName { get; }
    public int? OpaqueHeader { get; }

    public LinkRoot(string entryId, XAssetType serializedType, LinkRootIntent intent,
        AssetKey? asset, string? originalSerializedName, int? opaqueHeader)
    {
        EntryId = entryId switch
        {
            null or "" => throw new ArgumentException("Link root entry ID cannot be null or empty.", nameof(entryId)),
            _ when entryId.Contains('\0') => throw new ArgumentException("Link root entry ID cannot contain NUL.", nameof(entryId)),
            _ => entryId
        };
        SerializedType = Enum.IsDefined(serializedType) ? serializedType :
            throw new ArgumentOutOfRangeException(nameof(serializedType), serializedType, "Link root serialized type must be a defined XAssetType.");
        Intent = Enum.IsDefined(intent) ? intent :
            throw new ArgumentOutOfRangeException(nameof(intent), intent, "Unknown link root intent.");
        (Asset, OriginalSerializedName, OpaqueHeader) = (asset, originalSerializedName, opaqueHeader);

        if (intent is LinkRootIntent.Null or LinkRootIntent.OpaqueNative)
        {
            bool opaque = intent == LinkRootIntent.OpaqueNative;
            if (asset.HasValue || originalSerializedName != null || opaqueHeader.HasValue != opaque)
                throw new ArgumentException(opaque
                    ? "An opaque native root requires only an opaque header."
                    : "A null root cannot have an asset, serialized name, or opaque header.", nameof(intent));
            return;
        }

        if (asset is not { IsValid: true } key)
            throw new ArgumentException("An asset root requires a constructed, valid asset key.", nameof(asset));
        var family = CanonicalAssetFamily.FromSerializedType(serializedType);
        if (family != key.Family)
            throw new ArgumentException($"Asset family {key.Family} does not match canonical family {family} for serialized type {serializedType}.", nameof(asset));

        ArgumentException WireError(string text, Exception? inner = null) =>
            new(text, nameof(originalSerializedName), inner);
        if (originalSerializedName == null || originalSerializedName == "" && !AssetKey.AllowsEmptyWireName(family))
            throw WireError("An asset root requires its exact serialized wire name.");
        if (originalSerializedName.IndexOf('\0') >= 0)
            throw WireError("Serialized wire name cannot contain NUL.");
        if (opaqueHeader.HasValue)
            throw new ArgumentException("An asset root cannot have an opaque header.", nameof(opaqueHeader));
        bool external = intent == LinkRootIntent.External;
        if (originalSerializedName.StartsWith(',') != external)
            throw WireError(external ? "An external root wire name must begin with one comma."
                : "An owned root wire name cannot begin with a comma.");
        try
        {
            if (AssetKey.FromWireName(family, originalSerializedName) == key) return;
        }
        catch (ArgumentException error)
        {
            throw WireError("Serialized wire name is not a valid asset name.", error);
        }
        throw WireError("Serialized wire name does not normalize to the root asset key.");
    }
}
