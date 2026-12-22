using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Game.Assets.Material;
using IW4.Game.Math;
using IW4.Game.ScriptStrings;
using IW4.Game.Assets.Physics;

namespace IW4.Game.Assets.Physics
{
    public sealed class PhysMass
    {
        public Vec3 CenterOfMass { get; init; }  public Vec3 MomentsOfInertia { get; init; }
        public Vec3 ProductsOfInertia { get; init; }
    }

    public sealed class PhysPresetAsset : BaseAsset
    {
        public const int SerializedSize = 44;
        public override XAssetType SerializedAssetType => XAssetType.PhysPreset;
        public XPointer<string> NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public int SoundClassIndex { get; init; }
        public float Mass { get; init; }  public float Bounce { get; init; }
        public float Friction { get; init; }  public float BulletForceScale { get; init; }
        public float ExplosiveForceScale { get; init; }
        public XPointer<string> SndAliasPrefixPointer { get; init; }  public string? SndAliasPrefix { get; init; }
        public float PiecesSpreadFraction { get; init; }  public float PiecesUpwardVelocity { get; init; }
        public byte TempDefaultToCylinder { get; init; }  public byte PerSurfaceSndAlias { get; init; }
        public ushort Pad2A { get; init; }

        public static bool IsInfiniteFriction(float friction) => friction is >= float.MaxValue;
    }

    public sealed class PhysCollmapAsset : BaseAsset
    {
        public const int SerializedSize = 72;
        public override XAssetType SerializedAssetType => XAssetType.PhysCollmap;
        public XPointer<string> NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public int Count { get; init; }
        public XPointer<PhysGeomInfo[]> GeomsPointer { get; init; }  public IReadOnlyList<PhysGeomInfo> Geoms { get; init; } = [];
        public PhysMass Mass { get; init; } = new();
        public Bounds Bounds { get; init; } = new();
    }
}

namespace IW4.Game.Assets.XModel
{
    public sealed class XModelSurfsAsset : BaseAsset
    {
        public const int SerializedSize = 36;
        public override XAssetType SerializedAssetType => XAssetType.XModelSurfs;
        public XPointer<string> NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public XPointer<byte[]> SurfsPointer { get; init; }  public ushort NumSurfs { get; init; }
        public ushort Pad0A { get; init; }
        public IReadOnlyList<uint> PartBits { get; init; } = [];
        public IReadOnlyList<XSurface> Surfaces { get; init; } = [];
    }

    public sealed class XModelLodInfo
    {
        public const int SerializedSize = 40;
        private ushort count, start;
        private IReadOnlyList<uint> bits = [];
        private XPointer<byte[]> active;
        public float Dist { get; init; }
        public ushort NumSurfs { get => count; init => count = value; }
        // Keep the wire values for relinking after DB registration fixes up the live LOD. Authored LODs leave them null.
        public ushort? SerializedNumSurfs { get; init; }
        public ushort SurfIndex { get => start; init => start = value; }
        public ushort? SerializedSurfIndex { get; init; }
        public XPointer<XModelSurfsAsset> ModelSurfsPointer { get; init; }
        public IReadOnlyList<uint> PartBits { get => bits; init => bits = value; }
        public IReadOnlyList<uint>? SerializedPartBits { get; init; }
        public XPointer<byte[]> SurfsRuntimePointer { get => active; init => active = value; }
        public XModelSurfsAsset? ModelSurfs { get; init; }

        internal void ApplyCanonicalSurfaceFixup(ushort numSurfs, ushort surfIndex, IReadOnlyList<uint> partBits,
            XPointer<byte[]> surfsRuntimePointer) => (count, start, bits, active) = (numSurfs, surfIndex, partBits, surfsRuntimePointer);
    }

    public sealed class XModelAsset : BaseAsset
    {
        public const int SerializedSize = 288;
        public override XAssetType SerializedAssetType => XAssetType.XModel;
        public XPointer<string> NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public byte NumBones { get; init; }  public byte NumRootBones { get; init; }
        private byte surfaces;
        public byte NumSurfs { get => surfaces; init => surfaces = value; }
        // The loader saves the original +0x06 byte before canonical LOD fixups change the surface count.
        public byte? SerializedNumSurfs { get; init; }
        public XModelLodRampType LodRampType { get; init; }
        public float Scale { get; init; }
        public IReadOnlyList<uint> NoScalePartBits { get; init; } = [];
        public XPointer<ushort[]> BoneNamesPointer { get; init; }
        public IReadOnlyList<ScriptStringReference> BoneNames { get; init; } = [];
        public XPointer<byte[]> ParentListPointer { get; init; }  public IReadOnlyList<byte> ParentList { get; init; } = [];
        public XPointer<short[]> QuatsPointer { get; init; }  public IReadOnlyList<short> Quats { get; init; } = [];
        public XPointer<float[]> TransPointer { get; init; }  public IReadOnlyList<float> Trans { get; init; } = [];
        public XPointer<byte[]> PartClassificationPointer { get; init; }
        public IReadOnlyList<byte> PartClassification { get; init; } = [];
        public XPointer<byte[]> BaseMatPointer { get; init; }  public IReadOnlyList<DObjAnimMat> BaseMat { get; init; } = [];
        public XPointer<XPointer<MaterialAsset>[]> MaterialHandlesPointer { get; init; }
        public IReadOnlyList<XPointer<MaterialAsset>> MaterialPointers { get; init; } = [];
        public IReadOnlyList<MaterialAsset?> Materials { get; init; } = [];
        public IReadOnlyList<XModelLodInfo> Lods { get; init; } = [];
        public byte MaxLoadedLod { get; init; }  public byte NumLods { get; init; }
        public byte CollLod { get; init; }
        public XModelFlags Flags { get; init; }
        public XPointer<byte[]> CollSurfsPointer { get; init; }  public int NumCollSurfs { get; init; }
        public int Contents { get; init; }
        public IReadOnlyList<XModelCollSurf> CollSurfs { get; init; } = [];
        public XPointer<byte[]> BoneInfoPointer { get; init; }  public IReadOnlyList<XBoneInfo> BoneInfo { get; init; } = [];
        public float Radius { get; init; }
        public Bounds Bounds { get; init; } = new();
        public XPointer<ushort[]> InvHighMipRadiusPointer { get; init; }
        public IReadOnlyList<ushort> InvHighMipRadius { get; init; } = [];
        public int MemUsage { get; init; }
        public XPointer<PhysPresetAsset> PhysPresetPointer { get; init; }  public PhysPresetAsset? PhysPreset { get; init; }
        public XPointer<PhysCollmapAsset> PhysCollmapPointer { get; init; }  public PhysCollmapAsset? PhysCollmap { get; init; }

        internal void ApplyCanonicalSurfaceCount(byte numSurfs) => surfaces = numSurfs;
    }
}
