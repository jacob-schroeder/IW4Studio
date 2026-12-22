using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Game.Math;

namespace IW4.Game.Assets.GameMap
{
    public sealed class GGlassData
    {
        public const int SerializedSize = 128;
        public int Offset { get; init; }
        public XPointer<GGlassPiece[]> GlassPiecesPointer { get; init; }
        public IReadOnlyList<GGlassPiece> GlassPieces { get; init; } = [];
        public int PieceCount { get; init; }
        public ushort DamageToWeaken { get; init; }  public ushort DamageToDestroy { get; init; }
        public int GlassNameCount { get; init; }
        public XPointer<GGlassName[]> GlassNamesPointer { get; init; }  public IReadOnlyList<GGlassName> GlassNames { get; init; } = [];
        public IReadOnlyList<byte> Pad14To7F { get; init; } = [];
    }

    public sealed class PathData
    {
        public const int SerializedSize = 40;
        public uint NodeCount { get; init; }
        public XPointer<PathNode[]> NodesPointer { get; init; }  public IReadOnlyList<PathNode> Nodes { get; init; } = [];
        public XPointer<PathBaseNode[]> BaseNodesPointer { get; init; }
        public IReadOnlyList<PathBaseNode> BaseNodes { get; init; } = [];
        public uint ChainNodeCount { get; init; }
        public XPointer<ushort[]> ChainNodeForNodePointer { get; init; }
        public IReadOnlyList<ushort> ChainNodeForNode { get; init; } = [];
        public XPointer<ushort[]> NodeForChainNodePointer { get; init; }
        public IReadOnlyList<ushort> NodeForChainNode { get; init; } = [];
        public int VisBytes { get; init; }
        public XPointer<byte[]> PathVisPointer { get; init; }  public IReadOnlyList<byte> PathVis { get; init; } = [];
        public int NodeTreeCount { get; init; }
        public XPointer<PathNodeTree[]> NodeTreePointer { get; init; }  public IReadOnlyList<PathNodeTree> NodeTree { get; init; } = [];
    }

    public sealed class VehicleTrack
    {
        public const int SerializedSize = 8;
        public XPointer<VehicleTrackSegment[]> SegmentsPointer { get; init; }
        public IReadOnlyList<VehicleTrackSegment> Segments { get; init; } = [];
        public int SegmentCount { get; init; }
    }

    public sealed class GameWorldMpAsset : BaseAsset
    {
        public const int SerializedSize = 8;
        public override XAssetType SerializedAssetType => XAssetType.GameMapMp;
        public XPointer<string> NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public XPointer<GGlassData> GlassDataPointer { get; init; }  public GGlassData? GlassData { get; init; }
    }

    public sealed class GameWorldSpAsset : BaseAsset
    {
        public const int SerializedSize = 56;
        public override XAssetType SerializedAssetType => XAssetType.GameMapSp;
        public XPointer<string> NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public PathData Path { get; init; } = new();
        public VehicleTrack VehicleTrack { get; init; } = new();
        public XPointer<GGlassData> GlassDataPointer { get; init; }  public GGlassData? GlassData { get; init; }
    }
}

namespace IW4.Game.Assets.MapEnts
{
    // The header stores three count/pointer pairs in model, hull, slab order. The arrays follow separately.
    public sealed class MapTriggers
    {
        public const int SerializedSize = 24;
        public uint Count { get; init; }
        public XPointer<TriggerModel[]> ModelsPointer { get; init; }  public IReadOnlyList<TriggerModel> Models { get; init; } = [];
        public uint HullCount { get; init; }
        public XPointer<TriggerHull[]> HullsPointer { get; init; }  public IReadOnlyList<TriggerHull> Hulls { get; init; } = [];
        public uint SlabCount { get; init; }
        public XPointer<TriggerSlab[]> SlabsPointer { get; init; }  public IReadOnlyList<TriggerSlab> Slabs { get; init; } = [];
    }

    public sealed class MapEntsAsset : BaseAsset
    {
        public const int SerializedSize = 44;
        public override XAssetType SerializedAssetType => XAssetType.MapEnts;
        public XPointer<string> NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public XPointer<byte[]> EntityStringPointer { get; init; }  public IReadOnlyList<byte> EntityStringBytes { get; init; } = [];
        public string? EntityString { get; init; }
        public int NumEntityChars { get; init; }
        public MapTriggers Trigger { get; init; } = new();
        public XPointer<Stage[]> StagesPointer { get; init; }  public IReadOnlyList<Stage> Stages { get; init; } = [];
        public byte StageCount { get; init; }
        public IReadOnlyList<byte> Pad29To2B { get; init; } = [];
    }

    public sealed class AddonMapEntsAsset : BaseAsset
    {
        public const int SerializedSize = 36;
        public override XAssetType SerializedAssetType => XAssetType.AddonMapEnts;
        public XPointer<string> NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public XPointer<byte[]> EntityStringPointer { get; init; }  public IReadOnlyList<byte> EntityStringBytes { get; init; } = [];
        public string? EntityString { get; init; }
        public int NumEntityChars { get; init; }
        public MapTriggers Trigger { get; init; } = new();
    }
}

namespace IW4.Game.Assets.ComWorld
{
    public sealed class ComWorldAsset : BaseAsset
    {
        public const int SerializedSize = 16;
        public override XAssetType SerializedAssetType => XAssetType.ComMap;
        public XPointer<string> NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public int IsInUse { get; init; }  public int PrimaryLightCount { get; init; }
        public XPointer<ComPrimaryLight[]> PrimaryLightsPointer { get; init; }
        public IReadOnlyList<ComPrimaryLight> PrimaryLights { get; init; } = [];
    }
}

namespace IW4.Game.Assets.FxMap
{
    public sealed class FxGlassSystem
    {
        public const int SerializedSize = 112;
        public int Offset { get; init; }  public int Time { get; init; }
        public int PrevTime { get; init; }
        public uint DefCount { get; init; }  public uint PieceLimit { get; init; }
        public uint PieceWordCount { get; init; }  public uint InitPieceCount { get; init; }
        public uint CellCount { get; init; }  public uint ActivePieceCount { get; init; }
        public uint FirstFreePiece { get; init; }  public uint GeoDataLimit { get; init; }
        public uint GeoDataCount { get; init; }  public uint InitGeoDataCount { get; init; }
        public XPointer<FxGlassDef[]> DefsPointer { get; init; }  public IReadOnlyList<FxGlassDef> Defs { get; init; } = [];
        public XPointer<FxGlassPiecePlace[]> PiecePlacesPointer { get; init; }
        public IReadOnlyList<FxGlassPiecePlace> PiecePlaces { get; init; } = [];
        public XPointer<FxGlassPieceState[]> PieceStatesPointer { get; init; }
        public IReadOnlyList<FxGlassPieceState> PieceStates { get; init; } = [];
        public XPointer<FxGlassPieceDynamics[]> PieceDynamicsPointer { get; init; }
        public IReadOnlyList<FxGlassPieceDynamics> PieceDynamics { get; init; } = [];
        public XPointer<FxGlassGeometryData[]> GeoDataPointer { get; init; }
        public IReadOnlyList<FxGlassGeometryData> GeoData { get; init; } = [];
        public XPointer<uint[]> IsInUsePointer { get; init; }  public IReadOnlyList<uint> IsInUse { get; init; } = [];
        public XPointer<uint[]> CellBitsPointer { get; init; }  public IReadOnlyList<uint> CellBits { get; init; } = [];
        public XPointer<byte[]> VisDataPointer { get; init; }  public IReadOnlyList<byte> VisData { get; init; } = [];
        public XPointer<Vec3[]> LinkOrgPointer { get; init; }  public IReadOnlyList<Vec3> LinkOrg { get; init; } = [];
        public XPointer<float[]> HalfThicknessPointer { get; init; }  public IReadOnlyList<float> HalfThickness { get; init; } = [];
        public XPointer<ushort[]> LightingHandlesPointer { get; init; }
        public IReadOnlyList<ushort> LightingHandles { get; init; } = [];
        public XPointer<FxGlassInitPieceState[]> InitPieceStatesPointer { get; init; }
        public IReadOnlyList<FxGlassInitPieceState> InitPieceStates { get; init; } = [];
        public XPointer<FxGlassGeometryData[]> InitGeoDataPointer { get; init; }
        public IReadOnlyList<FxGlassGeometryData> InitGeoData { get; init; } = [];
        public byte NeedToCompactData { get; init; }  public byte InitCount { get; init; }
        public ushort Pad66 { get; init; }
        public float EffectChanceAccum { get; init; }
        public int LastPieceDeletionTime { get; init; }
    }

    public sealed class FxWorldAsset : BaseAsset
    {
        public const int SerializedSize = 116;
        public override XAssetType SerializedAssetType => XAssetType.FxMap;
        public XPointer<string> NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public FxGlassSystem GlassSystem { get; init; } = new();
    }
}
