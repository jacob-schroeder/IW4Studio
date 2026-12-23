using IW4.Game.Assets;

namespace IW4.Studio.Documents;

public sealed record SourceAssetDumpCapture(
    AppliedAssetDefinitionsCapture Targets,
    IReadOnlyList<BaseAsset> Providers,
    int UnavailableSupportedAssetCount,
    int UnsupportedRowCount);
