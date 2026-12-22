using IW4.Game.Assets.XAnim;
using IW4.Formats.SourceFormat.Technique;
using static IW4.Formats.SourceFormat.SourceOutput;

namespace IW4.Formats.SourceFormat.XAnim;

public sealed class XAnimNativeExchange
{
    public XAnimPartsAsset Link(string sourceDirectory, string animationName)
    {
        var id = NormalizeOwnedAssetName(animationName, "XAnim");
        var source = File.ReadAllText(NativeSourcePath.Resolve(sourceDirectory, "xanim_native", id, ".json"));
        return NativeXAnimCodec.Deserialize(source, id);
    }

    public IReadOnlyList<string> Unlink(string sourceDirectory, XAnimPartsAsset animation)
    {
        ArgumentNullException.ThrowIfNull(animation);
        var id = NormalizeOwnedAssetName(animation.Name, "XAnim");
        var content = NativeXAnimCodec.Serialize(animation, id);
        return new SourceOutput(sourceDirectory).WriteTextBatch([($"xanim_native/{id}.json", writer => writer.WriteLine(content))]);
    }
}

public sealed class XAnimExchange
{
    public IReadOnlyList<string> Unlink(string sourceDirectory, XAnimPartsAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        var id = NormalizeOwnedAssetName(asset.Name, "XAnim");
        var clip = ConsoleXAnimReader.Read(asset, id);
        return new SourceOutput(sourceDirectory).WriteBinaryBatch([($"xanim/{id}", stream => CompiledXAnimWriter.Write(stream, clip))]);
    }

    // The preview samples bone poses from the decoded streams. Root motion stays in separate delta tracks.
    public XAnimPlaybackClip Decode(XAnimPartsAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        return new(ConsoleXAnimReader.Read(asset, string.IsNullOrWhiteSpace(asset.Name) ? "<unnamed XAnim>" : asset.Name));
    }

    public XAnimPlaybackClip Read(string sourceDirectory, string assetName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectory);
        var id = NormalizeOwnedAssetName(assetName, "XAnim");
        var folder = Path.GetFullPath(sourceDirectory);
        var file = Path.GetFullPath(Path.Combine(folder, "xanim", id));
        if (file.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            using var input = File.OpenRead(file);
            return new(CompiledXAnimReader.Read(input, assetName));
        }
        throw new InvalidDataException($"XAnim '{assetName}' resolves outside the source directory.");
    }
}
