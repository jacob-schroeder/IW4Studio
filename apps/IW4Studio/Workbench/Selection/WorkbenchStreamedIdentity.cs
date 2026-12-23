using IW4.Game.Assets;

namespace IW4.Studio.Desktop.Workbench.Selection;

/// <summary>
/// The asset type keeps image and sound ordinals distinct without retaining
/// the asset. Each browser assigns ordinals in its own capture order.
/// </summary>
public readonly record struct WorkbenchStreamedIdentity<TAsset> where TAsset : BaseAsset
{
    public WorkbenchStreamedIdentity(Guid documentId, int ordinal)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(documentId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfNegative(ordinal);
        DocumentId = documentId;
        Ordinal = ordinal;
    }

    public Guid DocumentId { get; }
    public int Ordinal { get; }
}
