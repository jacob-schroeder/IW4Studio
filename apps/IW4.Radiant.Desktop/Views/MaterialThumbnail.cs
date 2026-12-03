using System.ComponentModel;
using Avalonia.Media.Imaging;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.Views;

internal sealed class MaterialThumbnail(MaterialSource material) : INotifyPropertyChanged
{
    internal bool IsPreferredWorldMaterial { get; init; }
    internal string WorldMaterialStatus { get; init; } = "Preview only - IW4 world material source needed";
    internal string WorldMaterialDetail { get; init; } = "No compiler-ready IW4 world material source is loaded for this preview.";
    public string TileTip => IsAuthoringTool ? $"{WorldMaterialDetail}\n{AuthoringTip}" : WorldMaterialDetail;
    public string Name => material.Name;
    public bool IsSky => material.IsSky;
    public bool IsAuthoringTool => MaterialSource.IsEditorOnlyMaterial(Name, material);
    public string AuthoringTip
    {
        get
        {
            if (Name == ClipBrushMaterial.PlayerClip)
                return "clip_player - IW4 built-in. Blocks player movement. Apply to every face of a world brush.";
            if (Name == ClipBrushMaterial.WeaponClip)
                return "clip_weap - IW4 built-in. Blocks weapon fire. Apply to every face of a world brush.";
            if (Name == ClipBrushMaterial.Ladder)
                return "ladder - IW4 built-in. Makes a climbable volume. Apply to every face of a world brush.";
            if (Name == CaulkMaterial.Name)
                return "caulk - IW4 built-in. Keeps structural collision on an invisible brush face.";
            if (!IsAuthoringTool) return Name;
            if (Name is "portal" or "portal_nodraw")
                return $"{Name} - Use portal on the opening and portal_nodraw on its sides. The compiler uses the opening to partition visibility cells.";
            if (Name == "lightgrid_volume")
                return "lightgrid_volume - Defines where to bake light-grid samples for models. Use one or more closed world brushes.";
            if (Name == "trigger")
                return "trigger - Choose Brush type → Create trigger entity and select a trigger class. IW4 builds the trigger hull from the entity’s brushes.";
            if (Name == "volume")
                return "volume - Choose Brush type → Create volume entity → info_volume to build a native trigger hull from this volume.";
            string purpose = Name switch
            {
                "lightgrid_sky" => "Marks a region for light-grid sampling.",
                "mantle_on" or "mantle_over" => "Marks a surface for player mantling.",
                "origin" => "Marks the origin of a brush entity.",
                _ when Name.StartsWith("trigger", StringComparison.Ordinal) || Name.EndsWith("_trigger", StringComparison.Ordinal) =>
                    "Marks a trigger volume. Choose its IW4 entity type in Create → Gameplay entities.",
                _ when Name.StartsWith("clip", StringComparison.Ordinal) =>
                    "Marks collision. For a volume intended to block only players, use clip_player.",
                _ => "Marks an editor-only surface."
            };
            return $"{Name} - {purpose} Radiant has no built-in IW4 material rule for this name.";
        }
    }
    public bool HasNoPreview => !NeedsPreview && Preview is null;
    public Bitmap? Preview { get; private set; }
    internal MaterialSource Material => material;
    internal bool NeedsPreview { get; private set; } = material.PreviewDefinitionAvailable || material.UsesBuiltInToolArtwork;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void ReleasePreview()
    {
        Bitmap? old = Preview;
        Preview = null;
        NeedsPreview = true;
        PropertyChanged?.Invoke(this, new(nameof(Preview)));
        old?.Dispose();
    }

    internal void CompletePreview(Bitmap? preview)
    {
        NeedsPreview = false;
        Preview = preview;
        PropertyChanged?.Invoke(this, new(nameof(Preview)));
        PropertyChanged?.Invoke(this, new(nameof(HasNoPreview)));
    }
}
