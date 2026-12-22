using System.Collections.Immutable;
using IW4.Game.Database;
using IW4.Game.Database.Streaming;
using IW4.Game.Assets.Image;

namespace IW4.Streaming.Images;

// Preview decoding can use the top mip alone. Source export reads every native stream part.
public sealed class GfxImageStreamResolver : IDisposable
{
    readonly ImmutableArray<DbHeaderImageStreamEntry> defaults;
    readonly Dictionary<uint, ImmutableArray<DbHeaderImageStreamEntry>> languages;
    readonly ImagePackages packages;
    readonly object gate = new();
    int readers;
    bool closing, closed;

    public GfxImageStreamResolver(DbHeader header, string fastFilePath)
    {
        defaults = header.ImageStreamEntries;
        languages = header.LanguageTables.ToDictionary(table => table.LanguageMask, table => table.ImageStreamEntries);
        packages = new(fastFilePath);
    }

    // Read all four exact native parts for the selected language table.
    public bool TryReadStreamParts(GfxImageAsset image, uint languageMask, out IReadOnlyList<byte[]> parts, out string reason)
    {
        if (languages.TryGetValue(languageMask, out var table))
            return ReadNative(image, table, out parts, out reason);

        parts = [];
        reason = $"image stream language table 0x{languageMask:X} is unavailable";
        return false;
    }

    public bool TryReadStreamParts(GfxImageAsset image, out IReadOnlyList<byte[]> parts, out string reason) =>
        ReadNative(image, null, out parts, out reason);

    bool ReadNative(GfxImageAsset image, ImmutableArray<DbHeaderImageStreamEntry>? table,
        out IReadOnlyList<byte[]> parts, out string reason)
    {
        using var lease = new Lease(this);
        parts = [];
        reason = "";
        var sizes = GfxImageStreamData.ValidateProfileAndComputePartByteCounts(image.StreamData);
        if (image.StreamImageIndex is not { } id || id < 0)
        {
            reason = "image has no valid PS3 stream index";
            return false;
        }

        byte[][] data = new byte[GfxImageStreamData.EntryCount][];
        for (int partIndex = 0; partIndex != data.Length; ++partIndex)
        {
            if (sizes[partIndex] == 0) data[partIndex] = [];
            else if (!Read(image, id, partIndex, sizes[partIndex], table, out data[partIndex], out reason)) return false;
        }
        parts = data;
        return true;
    }

    public bool TryReadBestPayload(GfxImageAsset image, out byte[] payload, out int width, out int height, out string reason) =>
        Select(image, null, out payload, out width, out height, out reason);

    public bool TryReadMipPayloads(GfxImageAsset image, out IReadOnlyList<GfxImageStreamMipPayload> mips, out string reason)
    {
        List<GfxImageStreamMipPayload> chain = [];
        bool success = Select(image, chain, out _, out _, out _, out reason);
        mips = [];
        if (success) mips = chain;
        return success;
    }

    bool Select(GfxImageAsset image, List<GfxImageStreamMipPayload>? chain,
        out byte[] payload, out int width, out int height, out string reason)
    {
        using var lease = new Lease(this);
        payload = [];
        width = height = 0;
        if (image.StreamImageIndex is not { } id)
        {
            reason = "image has no PS3 stream index";
            return false;
        }

        reason = "no stream data";
        var profile = image.StreamData;
        var candidates = profile.Select((part, index) => (part, index))
            .Where(candidate => candidate.part.Width > 0 && candidate.part.Height > 0 && candidate.part.CumulativeByteCount != 0)
            .OrderByDescending(candidate => candidate.part.Width * candidate.part.Height);
        foreach (var (part, index) in candidates)
        {
            int count = checked(part.CumulativeByteCount - (index > 0 ? profile[index - 1].CumulativeByteCount : 0));
            if (chain is { Count: > 0 })
            {
                var previous = chain[^1];
                if (count <= 0 || Math.Max(previous.Width / 2, 1) != part.Width ||
                    Math.Max(previous.Height / 2, 1) != part.Height) break;
            }
            if (count <= 0)
            {
                reason = $"stream part {index} byte count is zero";
                continue;
            }
            if (!Read(image, id, index, count, null, out payload, out var failure))
            {
                reason = failure;
                if (chain is { Count: > 0 }) break;
                continue;
            }
            if (chain == null)
            {
                reason = "";
                width = part.Width;
                height = part.Height;
                return true;
            }
            if (GfxImageStreamMipTailSplitter.TrySplit(image, part, payload, out var tail))
                chain.AddRange(tail);
            else
                chain.Add(new(part.Width, part.Height, payload));
            if (chain.Count > 0) reason = "";
        }
        return chain is { Count: > 0 };
    }

    bool Read(GfxImageAsset image, int id, int part, int count, ImmutableArray<DbHeaderImageStreamEntry>? table,
        out byte[] data, out string reason)
    {
        data = [];
        int index = checked(id * GfxImageStreamData.EntryCount + part);
        DbHeaderImageStreamEntry entry;
        if (!table.HasValue && image.StreamEntries.Count == GfxImageStreamData.EntryCount)
            entry = image.StreamEntries[part];
        else
        {
            var entries = table ?? defaults;
            if (entries.Length <= index)
            {
                var label = table.HasValue ? "selected DB" : "DB";
                reason = $"stream index 0x{index:X} is outside the {label} header table";
                return false;
            }
            entry = entries[index];
        }
        if (!entry.IsEmpty) return packages.TryRead(entry, count, out data, out reason);
        reason = $"stream index 0x{index:X} is empty";
        return false;
    }

    readonly struct Lease : IDisposable
    {
        readonly GfxImageStreamResolver owner;
        public Lease(GfxImageStreamResolver owner)
        {
            this.owner = owner;
            lock (owner.gate)
            {
                if (owner.closing) throw new ObjectDisposedException(nameof(GfxImageStreamResolver));
                ++owner.readers;
            }
        }

        public void Dispose()
        {
            lock (owner.gate)
                if (--owner.readers == 0) Monitor.PulseAll(owner.gate);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            closing = true;
            while (readers > 0) Monitor.Wait(gate);
            if (closed) return;
            closed = true;
            packages.Dispose();
        }
    }
}
