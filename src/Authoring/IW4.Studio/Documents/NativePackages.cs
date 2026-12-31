using IW4.Game.Assets;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Sound;
using IW4.Game.Database;
using IW4.Game.Database.Streaming;
using IW4.Linker.Contracts;
using IW4.Linker.Packaging;
using IW4.Loaders.Database;
using IW4.Runtime.Assets.Images;
using IW4.Runtime.Assets.Sound;

namespace IW4.Studio.Documents;

public sealed record NativeStreamProviderInput(AssetKey Key, BaseAsset Definition,
    LoadedXZone? PhysicalOwner, LinkAssetProviderSource Source);

public sealed record NativeStreamPackageBuildResult(
    IReadOnlyList<LinkAssetProviderSource> Sources, byte[]? ImagePackage, byte[]? SoundPackage);

public sealed partial class FastFileEditingSession
{
    private DirectoryInfo? _streamSnapshot;
    private NativeStreamPackageBase? _nativeStreamPackageBase;

    private NativeStreamPackageBase CurrentSidecars()
    {
        ThrowIfDisposedCore();
        return _nativeStreamPackageBase ??= Workspace.IsBlank || string.IsNullOrWhiteSpace(Workspace.SourcePath)
            ? NativeStreamPackageBase.Empty : NativeStreamPackageBase.Capture(Workspace.SourcePath, out _streamSnapshot);
    }

    private bool CanReuseSavedZone() => _changeSet.IsEmpty &&
        _revision.LinkRequest.LanguageMask == _savedLanguageMask && !HasPendingScriptStringChangeCore();

    internal (FastFileSaveRevision Revision, NativeStreamPackageBase Streams, SavedFastFile? Saved,
        bool ReuseZone, bool UpdateHeader) CaptureSaveInputs()
    {
        lock (_gate)
        {
            Workspace.ThrowIfDisposed();
            return (_revision, CurrentSidecars(), _savedFile, CanReuseSavedZone(), HasPendingHeaderPropertiesChangeCore());
        }
    }
}

// Rebase streamed provider data into named sidecars for the destination zone.
// Existing numbered streams keep their physical identities.
public static class NativeStreamPackageBuilder
{
    internal static string ImageName(string file) =>
        DbHeaderImageStreamEntry.GetPackageFileName(DbHeaderImageStreamEntry.NamedFileIndex, file);
    internal static string SoundName(string file) =>
        StreamedSound.GetPackageFileName(StreamedSound.NamedFileIndex, file);

    public static NativeStreamPackageBuildResult Repackage(IReadOnlyList<NativeStreamProviderInput> providers,
        uint languageMask, byte[]? existingImages = null, byte[]? existingSounds = null)
    {
        var additions = Build(providers, languageMask, existingImages?.Length, existingSounds?.Length);
        var images = additions.ImagePackage is { } image
            ? Join(existingImages, existingImages?.Length ?? 0, image.Span) : null;
        var sounds = additions.SoundPackage is { } sound
            ? Join(existingSounds, SoundStart(existingSounds?.Length ?? 0), sound.Span) : null;
        return new(additions.Sources, images, sounds);
    }

    // Only the new bytes are materialized. References already address the final
    // package so the previous file can be streamed straight into the rebuilt zone.
    internal static (IReadOnlyList<LinkAssetProviderSource> Sources, ReadOnlyMemory<byte>? ImagePackage, ReadOnlyMemory<byte>? SoundPackage)
        Build(IReadOnlyList<NativeStreamProviderInput> providers, uint languageMask,
            int? imageLength = null, int? soundLength = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        if (!DbLanguageMask.IsSupported(languageMask)) throw new ArgumentOutOfRangeException(nameof(languageMask));

        List<NativeStreamProviderInput> images = [], sounds = [];
        foreach (var input in providers)
        {
            ArgumentNullException.ThrowIfNull(input);
            ArgumentNullException.ThrowIfNull(input.Definition);
            ArgumentNullException.ThrowIfNull(input.Source);
            switch (input.Definition)
            {
                case GfxImageAsset image when image.StreamData.Any(part => part.HasStreamingData):
                    images.Add(input);
                    break;
                case SoundAliasListAsset aliasList when aliasList.Aliases.Any(alias =>
                    alias.SoundFiles.Any(file => file.Streamed?.Source is StreamedSoundFileSource)):
                    sounds.Add(input);
                    break;
            }
        }

        List<LinkAssetProviderSource> replacements = [];
        var imageBytes = PackImages(images, languageMask, imageLength, replacements);
        var soundBytes = PackSounds(sounds, soundLength, replacements);
        return (replacements.AsReadOnly(), imageBytes, soundBytes);
    }

    private static LinkAssetProviderSource WithStreams(LinkAssetProviderSource original, BaseAsset definition,
        IEnumerable<ImageFileStreamLanguageReferences>? tables = null) =>
        new(definition, original.ImportResolver, tables ?? original.ImageStreamReferences,
            tables == null ? LinkAssetProviderSourceDisposition.AuthoredDetached : original.Disposition,
            original.ImportedDefinition, original.SerializedName);

    private static byte[] Join(byte[]? prior, int start, ReadOnlySpan<byte> addition)
    {
        var data = new byte[checked(start + addition.Length)];
        prior?.CopyTo(data, 0);
        addition.CopyTo(data.AsSpan(start));
        return data;
    }

    private static IReadOnlyList<byte[]> ReadParts(LoadedXZone owner, GfxImageAsset image, uint language)
    {
        var resolver = owner.ImagePayloadResolver;
        if (resolver is IGfxImageLanguagePayloadResolver multi)
        {
            if (multi.TryResolveStreamParts(image, language, out var parts, out var reason)) return parts;
            throw new InvalidDataException($"Cannot resolve image '{image.Name}' language 0x{language:X}: {reason}");
        }
        if (owner.Header.SelectedLanguageMask == language && resolver.TryResolveStreamParts(image, out var selected, out _))
            return selected;
        throw new InvalidDataException($"Image '{image.Name}' requires language 0x{language:X}, but its resolver cannot read language-specific streams.");
    }

    private static ReadOnlyMemory<byte>? PackImages(List<NativeStreamProviderInput> images, uint mask, int? priorLength,
        List<LinkAssetProviderSource> output)
    {
        List<ReadOnlyMemory<byte>> data = [];
        var ranges = new Dictionary<NativeStreamProviderInput, Dictionary<uint, int>>();
        foreach (var input in images)
        {
            var image = (GfxImageAsset)input.Definition;
            var owner = input.PhysicalOwner ?? throw new InvalidDataException($"Streamed image '{image.Name}' has no physical package owner.");
            var sizes = GfxImageStreamData.ValidateProfileAndComputePartByteCounts(image.StreamData);
            for (int bit = 0; bit < DbLanguageMask.BitCount; ++bit)
            {
                uint lang = 1u << bit;
                if ((mask & lang) == 0) continue;
                var pieces = ReadParts(owner, image, lang);
                if (pieces.Count != GfxImageStreamData.EntryCount)
                    throw new InvalidDataException($"Image '{image.Name}' language 0x{lang:X} did not resolve four stream parts.");
                if (!ranges.TryGetValue(input, out var offsets)) ranges[input] = offsets = [];
                offsets[lang] = data.Count;
                for (int i = 0; i < pieces.Count; ++i)
                {
                    int length = pieces[i].Length;
                    if (length != sizes[i])
                        throw new InvalidDataException($"Image '{image.Name}' part {i} resolved {length} bytes; expected {sizes[i]}.");
                    data.Add(pieces[i]);
                }
            }
        }

        if (!data.Any(part => !part.IsEmpty)) return null;
        var bundle = new ImageFilePackager().Package(DbHeaderImageStreamEntry.NamedFileIndex, data);
        const int prefix = DbHeader.UnsignedPrefixLength;
        if (priorLength is < prefix)
            throw new InvalidDataException("Existing named image package is shorter than its native prefix.");
        var bytes = priorLength.HasValue ? bundle.Bytes[prefix..] : bundle.Bytes;
        _ = checked((priorLength ?? 0) + bytes.Length);
        uint shift = (uint)((priorLength ?? prefix) - prefix);

        ImageFileStreamReference Adjust(ImageFileStreamReference part)
        {
            if (part.IsEmpty) return part;
            var entry = part.Entry;
            return new(entry with { SourceStart = checked(entry.SourceStart + shift), SourceEnd = checked(entry.SourceEnd + shift) }, part.ByteLength);
        }

        foreach (var (input, offsets) in ranges)
        {
            var merged = input.Source.ImageStreamReferences.Where(table => (table.LanguageMask & mask) == 0)
                .ToDictionary(table => table.LanguageMask);
            foreach (var (lang, start) in offsets)
            {
                var refs = bundle.References.Skip(start).Take(GfxImageStreamData.EntryCount).Select(Adjust).ToArray();
                merged[lang] = new(lang, Array.AsReadOnly(refs));
            }
            output.Add(WithStreams(input.Source, input.Definition, merged.Values));
        }
        return bytes;
    }

    internal static int SoundStart(int length) => checked((length + 2048 - 1) & -2048);

    private static ReadOnlyMemory<byte>? PackSounds(List<NativeStreamProviderInput> sounds, int? priorLength, List<LinkAssetProviderSource> output)
    {
        if (sounds.Count == 0) return null;
        var builder = new SoundFilePackager();
        List<(LinkAssetProviderSource Source, SoundAliasListAsset Asset)> updates = [];
        int start = SoundStart(priorLength ?? 0);
        foreach (var input in sounds)
        {
            var list = (SoundAliasListAsset)input.Definition;
            var owner = input.PhysicalOwner ?? throw new InvalidDataException($"Sound '{list.AliasName}' has no physical package owner.");

            SoundFile Repack(SndAlias alias, SoundFile file)
            {
                if (file.Streamed is not { Source: StreamedSoundFileSource } sound) return file;
                if (!owner.SoundPayloadResolver.TryResolvePayload(sound, out var bytes, out var reason))
                    throw new InvalidDataException($"Cannot resolve streamed sound '{list.AliasName}/{alias.AliasName}': {reason}");

                var changed = builder.AddPayload(bytes);
                if (priorLength.HasValue)
                {
                    var segment = changed.StreamFile!;
                    changed = new StreamedSound
                    {
                        FileIndex = StreamedSound.NamedFileIndex,
                        Source = new StreamedSoundFileSource
                        {
                            StreamFileOffset = checked(start + segment.StreamFileOffset),
                            StreamFileLength = segment.StreamFileLength
                        }
                    };
                }
                return new() { Type = file.Type, Offset = file.Offset, Exists = file.Exists, Padding = file.Padding, Payload = changed };
            }

            var aliases = list.Aliases.Select(alias =>
                WithFiles(alias, alias.SoundFiles.Select(file => Repack(alias, file)).ToArray())).ToArray();
            updates.Add((input.Source, new SoundAliasListAsset
            {
                Aliases = aliases, Count = aliases.Length, AliasesPointer = list.AliasesPointer,
                AliasName = list.AliasName, AliasNamePointer = list.AliasNamePointer
            }));
        }
        if (builder.PayloadCount == 0) return null;
        var package = builder.Bytes;
        _ = checked(start + package.Length);
        foreach (var (source, asset) in updates) output.Add(WithStreams(source, asset));
        return package;
    }

    private static SndAlias WithFiles(SndAlias alias, SoundFile[] files) => new()
    {
        SoundFiles = files, SoundFilesPointer = alias.SoundFilesPointer, SoundFileCount = files.Length,
        Offset = alias.Offset, Sequence = alias.Sequence, Flags = alias.Flags, StartDelay = alias.StartDelay,
        AliasName = alias.AliasName, AliasNamePointer = alias.AliasNamePointer,
        SecondaryAliasName = alias.SecondaryAliasName, SecondaryAliasNamePointer = alias.SecondaryAliasNamePointer,
        ChainAliasName = alias.ChainAliasName, ChainAliasNamePointer = alias.ChainAliasNamePointer,
        Subtitle = alias.Subtitle, SubtitlePointer = alias.SubtitlePointer,
        MixerGroup = alias.MixerGroup, MixerGroupPointer = alias.MixerGroupPointer,
        VolumeFalloffCurve = alias.VolumeFalloffCurve, VolumeFalloffCurvePointer = alias.VolumeFalloffCurvePointer,
        SpeakerMap = alias.SpeakerMap, SpeakerMapPointer = alias.SpeakerMapPointer,
        DistanceMin = alias.DistanceMin, DistanceMax = alias.DistanceMax, VelocityMin = alias.VelocityMin,
        VolumeMin = alias.VolumeMin, VolumeMax = alias.VolumeMax, PitchMin = alias.PitchMin, PitchMax = alias.PitchMax,
        EnvelopMin = alias.EnvelopMin, EnvelopMax = alias.EnvelopMax, EnvelopPercentage = alias.EnvelopPercentage,
        SlavePercentage = alias.SlavePercentage, Probability = alias.Probability,
        CenterPercentage = alias.CenterPercentage, LfePercentage = alias.LfePercentage
    };
}
