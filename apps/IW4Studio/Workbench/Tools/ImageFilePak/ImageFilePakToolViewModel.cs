using IW4.Game.Assets.Image;
using IW4.Studio.Desktop.Workbench.Selection;
using IW4.Studio.Documents;
using Material.Icons;

namespace IW4.Studio.Desktop.Workbench.Tools.ImageFilePak;

/// <summary>
/// Searchable, read-only view over every streamed GfxImage definition loaded
/// into the current workspace. Preview documents own their decode lifetime.
/// </summary>
public sealed class ImageFilePakToolViewModel : StreamedAssetBrowser<ImageFilePakEntryViewModel>
{
    public ImageFilePakToolViewModel(FastFileWorkspace workspace, IWorkbenchSelectionContext selectionContext)
        : base(workspace, selectionContext, WorkbenchAssetSelectionSource.ImageFilePak, "streamed images") { }

    public override MaterialIconKind EmptyIcon => MaterialIconKind.ImageOffOutline;

    private protected override bool Matches(ImageFilePakEntryViewModel entry, string query) =>
        string.Join(' ', entry.Name, entry.OwningFastFileName, entry.PackageText, entry.DimensionsText)
            .Contains(query, StringComparison.OrdinalIgnoreCase);

    private protected override IReadOnlyList<ImageFilePakEntryViewModel> CaptureEntries(
        FastFileWorkspace workspace, CancellationToken token)
    {
        var entries = new List<ImageFilePakEntryViewModel>();
        foreach (WorkspaceZone zone in workspace.LoadedZones)
        {
            token.ThrowIfCancellationRequested();
            GfxImageAsset[] streamedImages = zone.LoadResult.Context
                .GfxImagesByAddress.Values.Distinct()
                .Where(image => image.StreamData.Any(part => part.HasStreamingData))
                .OrderBy(image => image.Offset).ThenBy(image => image.Name, StringComparer.Ordinal)
                .ToArray();
            foreach (GfxImageAsset image in streamedImages)
            {
                token.ThrowIfCancellationRequested();
                entries.Add(new ImageFilePakEntryViewModel(
                    image,
                    zone.LoadResult.ImagePayloadResolver,
                    zone.PhysicalPath,
                    new WorkbenchStreamedIdentity<GfxImageAsset>(workspace.Document.DocumentId, entries.Count)));
            }
        }

        return Array.AsReadOnly(entries.ToArray());
    }
}
