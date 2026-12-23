using IW4.Game.Assets.Sound;
using IW4.Game.Zone;
using IW4.Runtime.Assets;
using IW4.Studio.Desktop.Workbench.Selection;
using IW4.Studio.Documents;
using Material.Icons;

namespace IW4.Studio.Desktop.Workbench.Tools.PackFilePak;

/// <summary>
/// Searchable, read-only view over packed streamed-sound rows referenced by
/// the Sound definitions loaded into the current workspace.
/// </summary>
public sealed class PackFilePakToolViewModel : StreamedAssetBrowser<PackFilePakEntryViewModel>
{
    public PackFilePakToolViewModel(FastFileWorkspace workspace, IWorkbenchSelectionContext selectionContext)
        : base(workspace, selectionContext, WorkbenchAssetSelectionSource.PackFilePak, "packed sounds") { }

    public override MaterialIconKind EmptyIcon => MaterialIconKind.MusicBoxMultipleOutline;

    private protected override bool Matches(PackFilePakEntryViewModel entry, string query) =>
        string.Join(' ', entry.Name, entry.AliasName, entry.ChoiceText, entry.OwningFastFileName,
            entry.PackageName, entry.RangeText)
            .Contains(query, StringComparison.OrdinalIgnoreCase);

    private protected override IReadOnlyList<PackFilePakEntryViewModel> CaptureEntries(
        FastFileWorkspace workspace, CancellationToken token)
    {
        var entries = new List<PackFilePakEntryViewModel>();
        if (workspace.LoadedZones.Count == 0)
            return Array.AsReadOnly(entries.ToArray());

        var zonesByOwner = workspace.LoadedZones
            .Where(zone => !zone.LoadResult.Context.ZoneOwner.IsNone)
            .ToDictionary(
                zone => zone.LoadResult.Context.ZoneOwner,
                zone => zone);
        var capturedProviderIds = new HashSet<long>();
        XAssetProviderContribution[] soundProviders = workspace.LoadedZones[0]
            .LoadResult.Context.AssetPool.Slots
            .Where(slot => slot.AssetType == XAssetType.Sound)
            .SelectMany(slot => slot.Providers)
            .Where(provider =>
                !provider.IsReferencePlaceholder &&
                provider.Asset is SoundAliasListAsset &&
                zonesByOwner.ContainsKey(provider.Owner))
            .OrderBy(provider => provider.RegistrationSequence)
            .ToArray();

        foreach (XAssetProviderContribution provider in soundProviders)
        {
            token.ThrowIfCancellationRequested();
            if (!capturedProviderIds.Add(provider.Id.Value))
                continue;

            WorkspaceZone zone = zonesByOwner[provider.Owner];
            var sound = (SoundAliasListAsset)provider.Asset;

            for (int aliasIndex = 0;
                 aliasIndex < sound.Aliases.Count;
                 aliasIndex++)
            {
                SndAlias alias = sound.Aliases[aliasIndex];
                for (int fileIndex = 0;
                     fileIndex < alias.SoundFiles.Count;
                     fileIndex++)
                {
                    SoundFile file = alias.SoundFiles[fileIndex];
                    if (file.Exists == 0 ||
                        file.Streamed is not
                        {
                            FileIndex: > 0,
                            StreamFile: { StreamFileLength: > 0 }
                        })
                    {
                        continue;
                    }

                    entries.Add(new PackFilePakEntryViewModel(
                        sound,
                        zone.LoadResult.SoundPayloadResolver,
                        zone.PhysicalPath,
                        aliasIndex,
                        fileIndex,
                        new WorkbenchStreamedIdentity<SoundAliasListAsset>(
                            workspace.Document.DocumentId,
                            entries.Count)));
                }
            }
        }

        return Array.AsReadOnly(entries.ToArray());
    }
}
