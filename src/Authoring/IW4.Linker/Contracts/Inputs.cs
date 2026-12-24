using System.Numerics;
using System.Runtime.CompilerServices;
using IW4.Game.Assets;
using IW4.Game.Assets.Image;
using IW4.Game.Database;
using IW4.Game.Database.Streaming;
using IW4.Game.Pointers;
using IW4.Linker.Plans;

namespace IW4.Linker.Contracts;

internal static class LinkInput
{
    internal static T[] Copy<T>(IEnumerable<T> items, string error,
        [CallerArgumentExpression(nameof(items))] string? param = null) where T : class
    {
        ArgumentNullException.ThrowIfNull(items, param);
        return items.Select(item => item ?? throw new ArgumentException(error, param)).ToArray();
    }
}

// Root occurrence order and provider precedence are part of the link input.
// Native provider pointers need an earlier publishable body in that order.
public sealed class ZoneLinkRequest
{
    readonly Lazy<LinkAssetPool> pool;
    public LinkAssetPool Assets => pool.Value;
    public IReadOnlyList<LinkRoot> Roots { get; }
    public IReadOnlyList<string?> ScriptStrings { get; }
    public uint LanguageMask { get; }
    public uint SelectedLanguageMask { get; }
    public int DecodedByteCapacityHint { get; }
    internal int LanguageCount => BitOperations.PopCount(LanguageMask);

    public ZoneLinkRequest(LinkAssetPool assets, IEnumerable<LinkRoot> roots, uint languageMask,
        uint selectedLanguageMask, IEnumerable<string?> scriptStrings, int decodedByteCapacityHint = 0)
        : this(new Lazy<LinkAssetPool>(assets ?? throw new ArgumentNullException(nameof(assets))),
            roots, languageMask, selectedLanguageMask, scriptStrings, decodedByteCapacityHint) { }

    public ZoneLinkRequest(Lazy<LinkAssetPool> assets, IEnumerable<LinkRoot> roots, uint languageMask,
        uint selectedLanguageMask, IEnumerable<string?> scriptStrings, int decodedByteCapacityHint = 0)
    {
        pool = assets ?? throw new ArgumentNullException(nameof(assets));
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(scriptStrings);
        LanguageMask = DbLanguageMask.IsSupported(languageMask) ? languageMask :
            throw new ArgumentOutOfRangeException(nameof(languageMask), "Language mask must contain supported PS3 IW4 language bits.");
        SelectedLanguageMask = DbLanguageMask.IsSingleLanguage(selectedLanguageMask) && (languageMask & selectedLanguageMask) != 0
            ? selectedLanguageMask
            : throw new ArgumentOutOfRangeException(nameof(selectedLanguageMask), "Selected language must be one bit present in the language mask.");
        DecodedByteCapacityHint = decodedByteCapacityHint >= 0 ? decodedByteCapacityHint :
            throw new ArgumentOutOfRangeException(nameof(decodedByteCapacityHint));

        Roots = Array.AsReadOnly(LinkInput.Copy(roots, "Link roots cannot contain null."));
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (Roots.Any(root => !ids.Add(root.EntryId)))
            throw new ArgumentException("Link root entry IDs must be unique.", nameof(roots));

        ScriptStrings = Array.AsReadOnly(scriptStrings.ToArray());
        if (ScriptStrings.Count > 65536)
            throw new ArgumentException("Script-string tables cannot exceed the 16-bit zone-local index range.", nameof(scriptStrings));
    }

    public ZoneLinkRequest WithMetadata(uint languageMask, uint selectedLanguageMask, IEnumerable<string?> scriptStrings)
        => new(pool, Roots, languageMask, selectedLanguageMask, scriptStrings, DecodedByteCapacityHint);
}

public enum LinkAssetProviderSourceDisposition { PreserveImportedIdentity, AuthoredDetached }

// Object identity distinguishes captures without retaining loader addresses or provider IDs.
public sealed class LinkAssetImportIdentityScope { }

public interface ILinkAssetImportResolver
{
    LinkAssetImportIdentityScope IdentityScope { get; }
    PointerRelocation ResolvePointer(BaseAsset provider, XPointerReference pointer, string fieldPath);
    PointerRelocation ResolveProviderRootPointer(BaseAsset provider, int rootRelativeOffset, string fieldPath);
    IReadOnlyList<AllocationReference> ResolveDirectStorageRange(PointerRelocation pointer, int byteLength, string fieldPath);
    AliasCellSymbol ResolveAliasCell(PointerRelocation pointer, string fieldPath);
    SymbolReference? ResolveAliasCellValue(AliasCellSymbol aliasCell, string fieldPath);
}

// Resolve pointers against the original import while emitting field values from the edited clone.
public sealed class LinkAssetProviderSource
{
    public BaseAsset Definition { get; }
    public string? SerializedName { get; }
    public ILinkAssetImportResolver? ImportResolver { get; }
    public BaseAsset ImportedDefinition { get; }
    public IReadOnlyList<ImageFileStreamLanguageReferences> ImageStreamReferences { get; }
    public LinkAssetProviderSourceDisposition Disposition { get; }

    public LinkAssetProviderSource(BaseAsset definition, ILinkAssetImportResolver? importResolver = null,
        IEnumerable<ImageFileStreamLanguageReferences>? imageStreamReferences = null,
        LinkAssetProviderSourceDisposition disposition = LinkAssetProviderSourceDisposition.PreserveImportedIdentity,
        BaseAsset? importedDefinition = null, string? serializedName = null)
    {
        Disposition = Enum.IsDefined(disposition) ? disposition :
            throw new ArgumentOutOfRangeException(nameof(disposition));
        ArgumentNullException.ThrowIfNull(definition);
        (Definition, SerializedName) = (definition, serializedName ?? definition.SerializedAssetName);
        (ImportResolver, ImportedDefinition) = (importResolver, importedDefinition ?? definition);
        ImageStreamReferences = imageStreamReferences == null ? Array.Empty<ImageFileStreamLanguageReferences>() :
            Array.AsReadOnly(LinkInput.Copy(imageStreamReferences,
                "Imagefile language reference contributions cannot contain null."));
    }

    public LinkAssetProviderSource AsAuthoredDetached()
    {
        const LinkAssetProviderSourceDisposition detached = LinkAssetProviderSourceDisposition.AuthoredDetached;
        return Disposition == detached ? this :
            new(Definition, ImportResolver, ImageStreamReferences, detached, ImportedDefinition, SerializedName);
    }
}

// Keep the five DB header fields. The destination file determines the new header offset.
public sealed class ImageFileStreamReference
{
    public DbHeaderImageStreamEntry Entry { get; }
    public int ByteLength { get; }
    public bool IsEmpty => ByteLength == 0;

    public ImageFileStreamReference(DbHeaderImageStreamEntry entry, int byteLength)
    {
        ByteLength = byteLength >= 0 ? byteLength : throw new ArgumentOutOfRangeException(nameof(byteLength));
        if (IsEmpty && (entry.FileIndex != 0 || entry.SourceStart != 0 || entry.SourceEnd != 0 ||
                        entry.BlockOffset != 0 || entry.StreamOffset != 0))
            throw new ArgumentException("An empty imagefile reference requires five zero wire fields.", nameof(entry));
        if (!IsEmpty && entry.IsEmpty)
            throw new ArgumentException("A nonempty imagefile reference requires a nonempty DB-header entry.", nameof(entry));
        Entry = entry with { SerializedOffset = -1 };
    }
}

public sealed class ImageFileStreamLanguageReferences
{
    public uint LanguageMask { get; }
    public IReadOnlyList<ImageFileStreamReference> References { get; }

    public ImageFileStreamLanguageReferences(uint languageMask, IEnumerable<ImageFileStreamReference> references)
    {
        LanguageMask = DbLanguageMask.IsSingleLanguage(languageMask) ? languageMask :
            throw new ArgumentOutOfRangeException(nameof(languageMask), "An imagefile reference contribution requires exactly one language bit.");
        References = Array.AsReadOnly(LinkInput.Copy(references, "Imagefile language references cannot contain null."));
        if (References.Count != GfxImageStreamData.EntryCount)
            throw new ArgumentException($"A GfxImage requires exactly {GfxImageStreamData.EntryCount} imagefile references per language.", nameof(references));
    }
}
