using IW4.Formats.SourceFormat.XAnim;
using IW4.Game.Assets.GameMap;
using IW4.Game.Assets.Sound;
using IW4.Game.Assets.Weapon;
using IW4.Game.Assets.XAnim;
using IW4.Game.Assets.XModel;
using IW4.Game.Zone;
using IW4.Render;
using IW4.Render.EditorPreview;
using IW4.Render.Navigation;
using IW4.Runtime.Assets;
using IW4.Studio.Desktop.Editors.Weapon;
using IW4.Studio.Desktop.Editors.XAnim;
using IW4.Studio.Documents;
using Slot = IW4.Game.Assets.Weapon.WeaponAnimationSlot;

namespace IW4.Studio.Desktop.Rendering.WalkWeapons;

internal static class WalkWeaponAssets
{
    private static readonly Slot[] ActionSlots =
    [
        Slot.Fire, Slot.LastShot, Slot.EmptyIdle, Slot.AdsFire, Slot.AdsLastShot, Slot.AdsUp, Slot.AdsDown,
        Slot.Reload, Slot.ReloadEmpty, Slot.ReloadStart, Slot.ReloadEnd,
        Slot.SprintIn, Slot.SprintLoop, Slot.SprintOut
    ];

    internal static IReadOnlyList<string> List(FastFileWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        if (workspace.IsBlank)
            return [];

        return workspace.LoadedZone.Context.AssetPool.Slots
            .Where(entry => entry.AssetType == XAssetType.Weapon &&
                !entry.ActiveProvider.IsReferencePlaceholder && entry.CanonicalAsset is WeaponAsset &&
                !string.IsNullOrWhiteSpace(entry.Name))
            .Select(entry => entry.Name)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static WalkWeapon Load(
        FastFileWorkspace workspace,
        string name,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        cancellationToken.ThrowIfCancellationRequested();
        if (workspace.IsBlank)
            throw new InvalidDataException("Walk requires a loaded fastfile workspace.");

        XAssetPool pool = workspace.LoadedZone.Context.AssetPool;
        long revision = pool.Revision;
        if (!pool.TryResolve(XAssetType.Weapon, name, out WeaponAsset? weapon) || weapon is null ||
            !pool.TryGetEntry(weapon, out var entry) || entry.IsReferencePlaceholder)
        {
            throw new InvalidDataException($"Weapon '{name}' has no loaded definition in the asset pool.");
        }

        WeaponDef definition = weapon.Definition ??
            throw new InvalidDataException($"Weapon '{name}' has no weapon definition.");
        XModelAsset? fallbackHands = definition.HandModel is null ? CampaignHands(workspace) : null;
        if (!WeaponAnimationAssembly.TryResolve(workspace, definition, includeKnife: false,
                out var components, out string? reason, fallbackHands))
            throw new InvalidDataException($"Weapon '{name}' - {reason}");
        var hands = components[0].Model;
        cancellationToken.ThrowIfCancellationRequested();

        var sounds = new WalkWeaponSounds(definition.PrimarySounds);
        XAnimPlaybackClip idleClip = LoadClip(pool, weapon, Slot.Idle, sounds) ??
            throw new InvalidDataException($"Weapon '{name}' has no loaded idle animation.");
        var built = XAnimModelPreview.Build(workspace, idleClip, components, []);
        if (built.PoseScene is not { } idleScene || built.ModelScene is not { } modelScene)
            throw new InvalidDataException($"Weapon '{name}' idle assembly could not be built: {built.Reason}");

        var clips = new Dictionary<Slot, XAnimPreviewScene> { [Slot.Idle] = idleScene };
        foreach (Slot slot in ActionSlots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var clip = LoadClip(pool, weapon, slot, sounds);
            if (clip is null) continue;
            if (!idleScene.TryBindClip(clip, out var scene, out string blocker) || scene is null)
                throw new InvalidDataException($"Weapon '{name}' cannot play {slot} - {blocker}");
            clips.Add(slot, scene);
        }
        if (!clips.ContainsKey(Slot.Fire))
            throw new InvalidDataException($"Weapon '{name}' has no loaded fire animation.");

        int viewBoneIndex = FindBone(idleScene, "tag_view", 0, hands.NumBones);
        if (viewBoneIndex < 0)
            throw new InvalidDataException($"Weapon '{name}' hands model '{hands.Name}' has no tag_view camera anchor.");

        // TU1.14 0x339F8 checks WeaponDef +0x670. useTagFlashSilenced defaults on at 0x1E838.
        string flashTag = definition.TailFlags.Silenced != 0 ? "tag_flash_silenced" : "tag_flash";
        int flashBoneIndex = FindBone(idleScene, flashTag, hands.NumBones, idleScene.BoneCount);
        XModelRenderLod lod = modelScene.Lods.FirstOrDefault() ??
            throw new InvalidDataException($"Weapon '{name}' view models have no renderable geometry.");
        IReadOnlySet<int> hiddenBones = ResolveHiddenBones(weapon, idleScene, hands.NumBones);
        var pose = new WalkWeaponPose(clips, components, viewBoneIndex, flashBoneIndex);
        var effects = WalkWeaponEffectLoader.Load(workspace, definition, weapon.Variant.ImpactType,
            flashBoneIndex < 0 ? flashTag : null, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (pool.Revision != revision)
            throw new InvalidDataException("The asset pool changed while loading the weapon. Select it again.");
        return new WalkWeapon(lod, hiddenBones, pose, weapon.Variant, definition, sounds, effects);
    }

    private static XModelAsset? CampaignHands(FastFileWorkspace workspace)
    {
        if (workspace.GetSingleTargetAsset<GameWorldSpAsset>()?.Name is not { } world)
            return null;

        // Campaign assigns the player's viewmodel in maps/_loadout.gsc, or in
        // maps/gulag_code.gsc for Gulag. The separate viewhands_player_* rigs are for scripted scenes.
        string? missionHands = Path.GetFileNameWithoutExtension(world).ToLowerInvariant() switch
        {
            "af_caves" or "af_chase" or "ending" or "estate" => "viewhands_tf141",
            "airport" => "viewhands_airport",
            "boneyard" => "viewhands_marine_sniper",
            "cliffhanger" or "contingency" => "viewhands_arctic",
            "dcemp" => "viewhands_us_army_dmg",
            "favela" or "favela_escape" => "viewhands_tf141_favela",
            "gulag" or "oilrig" => "viewhands_udt",
            _ => null
        };
        if (missionHands is not null &&
            XAnimModelPreview.TryResolveModel(workspace, missionHands, out var hands, out _))
            return hands;
        XAnimModelPreview.TryResolveModel(workspace, "viewmodel_base_viewhands", out var fallback, out _);
        return fallback;
    }

    private static int FindBone(XAnimPreviewScene scene, string name, int start, int end)
    {
        for (int index = start; index < Math.Min(end, scene.BoneCount); index++)
            if (scene.Bones[index].Name == name) return index;
        return -1;
    }

    private static IReadOnlySet<int> ResolveHiddenBones(
        WeaponAsset weapon,
        XAnimPreviewScene scene,
        int handsBoneCount)
    {
        if (handsBoneCount > scene.Bones.Count)
            throw new InvalidDataException($"Weapon '{weapon.Name}' hands skeleton exceeds the composed animation skeleton.");
        var hiddenNames = weapon.Variant.HideTags
            .Select(tag => tag.Text)
            .OfType<string>()
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .ToHashSet(StringComparer.Ordinal);
        if (hiddenNames.Count == 0)
            return new HashSet<int>();

        var hiddenBones = new HashSet<int>();
        for (int index = handsBoneCount; index < scene.Bones.Count; index++)
        {
            var bone = scene.Bones[index];
            if (hiddenNames.Contains(bone.Name) || hiddenBones.Contains(bone.ParentIndex))
                hiddenBones.Add(index);
        }
        return hiddenBones;
    }

    private static XAnimPlaybackClip? LoadClip(XAssetPool pool, WeaponAsset weapon, Slot slot, WalkWeaponSounds sounds)
    {
        int index = (int)slot;
        if (index >= weapon.Variant.AnimationNames.Count ||
            weapon.Variant.AnimationNames[index] is not { Length: > 0 } animationName ||
            string.IsNullOrWhiteSpace(animationName))
            return null;
        if (!pool.TryResolve(XAssetType.XAnim, animationName, out XAnimPartsAsset? animation) ||
            animation is null || !pool.TryGetEntry(animation, out var entry) || entry.IsReferencePlaceholder)
            return null;

        try
        {
            var clip = new XAnimExchange().Decode(animation);
            if (!float.IsFinite(clip.Framerate) || clip.Framerate <= 0)
                throw new InvalidDataException("The animation has no valid playback duration.");
            if (clip.NumFrames == 0 && slot is not (Slot.Idle or Slot.EmptyIdle)) return null;
            if (weapon.Definition is { } definition)
                BindSounds(pool, definition, slot, animation, sounds);
            return clip;
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException($"Weapon '{weapon.Name}' {slot} XAnim '{animationName}' could not be decoded: {exception.Message}", exception);
        }
    }

    private static void BindSounds(XAssetPool pool, WeaponDef definition, Slot slot,
        XAnimPartsAsset animation, WalkWeaponSounds sounds)
    {
        foreach (var marker in animation.Notify.OrderBy(note => note.Time))
        {
            string? name = marker.Name.Text;
            if (string.IsNullOrWhiteSpace(name) || !(marker.Time is >= 0 and <= 1)) continue;
            var mapping = definition.NoteTrackMaps.SoundMappings.FirstOrDefault(entry =>
                string.Equals(entry.Key.Text, name, StringComparison.OrdinalIgnoreCase));
            string alias = mapping?.Value.Text is { Length: > 0 } mapped ? mapped : name;
            // Other animation markers are script events, not sound requests.
            if (pool.TryResolve(XAssetType.Sound, alias, out SoundAliasListAsset? asset) && asset?.Aliases.Count > 0)
                sounds.AddMarker(slot, marker.Time, alias);
        }
    }
}
