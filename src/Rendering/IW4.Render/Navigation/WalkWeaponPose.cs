using System.Numerics;
using IW4.Formats.SourceFormat.XAnim;
using IW4.Game.Assets.Weapon;
using IW4.Render.EditorPreview;
using Slot = IW4.Game.Assets.Weapon.WeaponAnimationSlot;

namespace IW4.Render.Navigation;

// The action and the two sparse sight tracks share one skeleton and one skinning pass.
internal sealed class WalkWeaponPose
{
    private readonly IReadOnlyDictionary<Slot, XAnimPreviewScene> _clips;
    private readonly int _viewBone;
    private readonly int _flashBone;
    private readonly XAnimLocalBoneTransform[] _defaults;
    private readonly XAnimLocalBoneTransform[] _locals;
    private readonly XAnimLocalBoneTransform[] _alternate;
    private readonly XAnimLocalBoneTransform[] _tracks;
    private readonly Matrix4x4[] _transforms;

    internal WalkWeaponPose(IReadOnlyDictionary<Slot, XAnimPreviewScene> clips,
        IReadOnlyList<XAnimPreviewModelComponent> components, int viewBone, int flashBone)
    {
        _clips = clips;
        _viewBone = viewBone;
        _flashBone = flashBone;
        int bones = clips[Slot.Idle].BoneCount;
        _tracks = new XAnimLocalBoneTransform[clips.Values.Max(clip => clip.TrackCount)];
        _locals = new XAnimLocalBoneTransform[bones];
        _alternate = new XAnimLocalBoneTransform[bones];
        _transforms = new Matrix4x4[bones];
        Palette = new Matrix4x4[bones];
        _defaults = new XAnimLocalBoneTransform[bones];

        // TU1.14 DObjCalcAnim (0x296B18) uses zero translation deltas and
        // packed local rotations for untracked children, including tag_torso.
        int index = 0;
        foreach (var component in components)
        {
            var model = component.Model;
            if (model.Quats.Count != (model.NumBones - model.NumRootBones) * 4 || index + model.NumBones > bones)
                throw new InvalidDataException($"Invalid local rotation table for '{model.Name}'.");
            for (int root = 0; root < model.NumRootBones; root++)
                _defaults[index++] = new XAnimLocalBoneTransform(Quaternion.Identity, Vector3.Zero);
            var q = model.Quats;
            for (int i = 0; i < q.Count; i += 4)
            {
                var rotation = new Quaternion(q[i], q[i + 1], q[i + 2], q[i + 3]);
                _defaults[index++] = new XAnimLocalBoneTransform(
                    rotation.LengthSquared() > 0 ? Quaternion.Normalize(rotation) : Quaternion.Identity, Vector3.Zero);
            }
        }
        if (index != bones)
            throw new InvalidDataException("Viewmodel components do not match the animation skeleton.");
    }

    internal Matrix4x4[] Palette { get; }
    internal Vector3 ViewOrigin => _transforms[_viewBone].Translation;
    internal Matrix4x4? FlashTag => _flashBone < 0 ? null : _transforms[_flashBone];
    internal bool Has(Slot slot) => _clips.ContainsKey(slot);

    // 0x8B3E0 indexes pairs at 0x731FC0. Reload and sprint clips are scaled
    // to their configured durations. Fire and idle use their own frame rates.
    internal double Duration(Slot slot, WeaponTimingFields timing)
    {
        int milliseconds = slot switch
        {
            Slot.Reload => timing.ReloadTime,
            Slot.ReloadEmpty => timing.ReloadEmptyTime,
            Slot.ReloadStart => timing.ReloadStartTime,
            Slot.ReloadEnd => timing.ReloadEndTime,
            Slot.SprintIn => timing.SprintInTime,
            Slot.SprintLoop => timing.SprintLoopTime,
            Slot.SprintOut => timing.SprintOutTime,
            _ => 0
        };
        return milliseconds > 0 ? milliseconds / 1000d : _clips[slot].Clip.DurationSeconds;
    }

    internal void Sample(Slot action, float progress, float aim, float upWeight)
    {
        var scene = _clips[action];
        _defaults.CopyTo(_locals, 0);
        scene.ApplyTracks(progress * scene.Clip.NumFrames, _tracks, _locals);
        if (aim > 0)
            ApplyAim(aim, upWeight);
        scene.ProjectPose(_locals, _transforms, Palette);
    }

    private void ApplyAim(float fraction, float upWeight)
    {
        // TU1.14 0x8B890 scrubs both clips and crossfades their weights on reversal.
        _clips.TryGetValue(Slot.AdsUp, out var up);
        _clips.TryGetValue(Slot.AdsDown, out var down);
        if (up is null || (down is not null && upWeight <= 0))
        {
            if (down is not null)
                down.ApplyTracks((1 - fraction) * down.Clip.NumFrames, _tracks, _locals);
            return;
        }

        bool blend = down is not null && upWeight < 1;
        if (blend) _locals.CopyTo(_alternate, 0);
        up.ApplyTracks(fraction * up.Clip.NumFrames, _tracks, _locals);
        if (!blend || down is null) return;

        down.ApplyTracks((1 - fraction) * down.Clip.NumFrames, _tracks, _alternate);
        for (int i = 0; i < _locals.Length; i++)
        {
            var from = _alternate[i];
            var to = _locals[i];
            _locals[i] = new XAnimLocalBoneTransform(
                Quaternion.Slerp(from.Rotation, to.Rotation, upWeight),
                Vector3.Lerp(from.Translation, to.Translation, upWeight));
        }
    }
}
