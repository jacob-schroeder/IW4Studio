using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.XModel;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Fx;

namespace IW4.Game.Assets.LightDef
{
    public sealed class LightDefAsset : BaseAsset
    {
        public const int SerializedSize = 16;
        public override XAssetType SerializedAssetType => XAssetType.LightDef;
        public XPointer<string> NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public XPointer<GfxImageAsset> ImagePointer { get; init; }  public GfxImageAsset? Image { get; init; }
        public MaterialSamplerState SamplerState { get; init; }
        public byte[] Pad09To0B { get; init; } = [];
        public uint LmapLookupStart { get; init; }
    }
}

namespace IW4.Game.Assets.Fx
{
    public sealed class FxEffectDefAsset : BaseAsset
    {
        public const int SerializedSize = 32;
        public override XAssetType SerializedAssetType => XAssetType.Fx;
        public XPointer<string> NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public FxEffectFlags Flags { get; init; }
        public int TotalSize { get; init; }  public int MsecLoopingLife { get; init; }
        public int ElemDefCountLooping { get; init; }  public int ElemDefCountOneShot { get; init; }
        public int ElemDefCountEmission { get; init; }
        public int ElemDefCount => checked((ElemDefCountOneShot + ElemDefCountLooping) + ElemDefCountEmission);
        public XPointer<FxElemDef[]> ElemDefsPointer { get; init; }  public IReadOnlyList<FxElemDef> ElemDefs { get; init; } = [];
    }
}

namespace IW4.Game.Assets.ImpactFx
{
    public sealed class FxImpactTableAsset : BaseAsset
    {
        public const int SerializedSize = 8, EntryCount = 15;
        public override XAssetType SerializedAssetType => XAssetType.ImpactFx;
        public XPointer<string> NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public XPointer<FxImpactEntry[]> EntriesPointer { get; init; }  public IReadOnlyList<FxImpactEntry> Entries { get; init; } = [];
    }
}

namespace IW4.Game.Assets.Tracer
{
    public readonly record struct TracerColor(float Red, float Green, float Blue, float Alpha)
    {
        public const int SerializedSize = 4 * sizeof(float);
    }

    public sealed class TracerDefAsset : BaseAsset
    {
        public const int SerializedSize = 112, ColorCount = 5;
        public override XAssetType SerializedAssetType => XAssetType.Tracer;
        public XString NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public XPointer<MaterialAsset> MaterialPointer { get; init; }  public MaterialAsset? Material { get; init; }
        public uint DrawInterval { get; init; }
        public float Speed { get; init; }  public float BeamLength { get; init; }
        public float BeamWidth { get; init; }  public float ScrewRadius { get; init; }
        public float ScrewDistance { get; init; }
        public IReadOnlyList<TracerColor> Colors { get; init; } = [];
    }
}
