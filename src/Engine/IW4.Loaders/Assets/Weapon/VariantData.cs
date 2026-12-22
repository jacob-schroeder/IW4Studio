using IW4.Game.Assets.Material;
using IW4.Game.Assets.Weapon;
using IW4.Game.Math;
using IW4.Game.Pointers;
using NameCell = IW4.Game.Pointers.XPointer<string>;

namespace IW4.Loaders.Assets.Weapon;

internal sealed record WeaponVariantRoot(int Offset, NameCell InternalNamePointer,
    XPointer<WeaponDef> DefinitionPointer, NameCell DisplayNamePointer, XPointer<ushort[]> HideTagsPointer,
    XPointer<NameCell[]> AnimationNamesPointer, float AdsZoomFov, int AdsTransitionInTime,
    int AdsTransitionOutTime, int ClipSize, WeaponImpactType ImpactType, int FireTime,
    WeaponIconRatio DpadIconRatio, float PenetrateMultiplier, float AdsViewKickCenterSpeed,
    float HipViewKickCenterSpeed, NameCell AlternateWeaponNamePointer, uint AlternateWeaponIndex,
    int AlternateRaiseTime, XPointer<MaterialAsset> KillIconPointer, XPointer<MaterialAsset> DpadIconPointer,
    int FireAnimLength, int FirstRaiseTime, int AmmoDropStockMax, float AdsDofStart, float AdsDofEnd,
    ushort AiVsAiAccuracyGraphKnotCount, ushort AiVsPlayerAccuracyGraphKnotCount,
    XPointer<Vec2[]> AiVsAiAccuracyGraphKnotsPointer, XPointer<Vec2[]> AiVsPlayerAccuracyGraphKnotsPointer,
    byte MotionTracker, byte Enhanced, byte DpadIconShowsAmmo, byte Padding73);

internal sealed record SoundAliasCellPayload(NameCell ValuePointer, string? Value)
{
    public static SoundAliasCellPayload Empty { get; } = new(default(NameCell), null);
}

internal sealed record SoundAliasCellArrayPayload(IReadOnlyList<NameCell> Pointers,
    IReadOnlyList<NameCell> ValuePointers, IReadOnlyList<string?> Values);
