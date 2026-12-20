using IW4.Game.Assets.Fx;
using IW4.Game.Assets.GfxMap;

namespace MapConverter.Game.IW4.PC.Readers;

internal sealed partial class Iw4PcZone
{
    private FxEffectDefAsset ReadEffect(int p)
    {
        string? name = String(p);
        int looping = I32(p + 16), oneShot = I32(p + 20), emission = I32(p + 24);
        int count = checked(looping + oneShot + emission);
        return new FxEffectDefAsset
        {
            Name = name, Flags = (FxEffectFlags)I32(p + 4), TotalSize = I32(p + 8), MsecLoopingLife = I32(p + 12),
            ElemDefCountLooping = looping, ElemDefCountOneShot = oneShot, ElemDefCountEmission = emission,
            ElemDefs = Rows(ArrayAt(p + 28, count, 252), count, 252, ReadElement)
        };
    }

    private FxElemDef ReadElement(int p)
    {
        FxFloatRange Range(int a) => new(F32(a), F32(a + 4));
        FxElemVelStateInFrame Velocity(int a) => new(new(Vec(a), Vec(a + 12)), new(Vec(a + 24), Vec(a + 36)));
        FxElemVisualState State(int a) => new(GfxColor.FromRgba(B(a), B(a + 1), B(a + 2), B(a + 3)),
            F32(a + 4), F32(a + 8), F32(a + 12), F32(a + 16), F32(a + 20));
        var type = (FxElemType)B(p + 176);
        byte count = B(p + 177);
        int velocities = B(p + 178) + 1, states = B(p + 179) + 1;
        int vel = ArrayAt(p + 180, velocities, 96);
        int vis = ArrayAt(p + 184, states, 48);
        FxElemDefVisuals Visual(int a) => new()
        {
            Visual = type switch
            {
                FxElemType.Model => new FxModelVisual { Model = Model(a) },
                FxElemType.Runner => new FxEffectVisual { EffectDef = new() { Name = String(a) } },
                FxElemType.Sound => new FxSoundVisual { SoundName = String(a) },
                FxElemType.OmniLight or FxElemType.SpotLight => new FxNoChildVisual { Reserved = I32(a) },
                _ => new FxMaterialVisual { Material = Material(a) }
            }
        };
        FxElemDefVisuals single = new();
        FxElemMarkVisuals[] marks = [];
        FxElemDefVisuals[] visuals = [];
        if (type == FxElemType.Decal)
            marks = Rows(ArrayAt(p + 188, count, 8), count, 8, m =>
                new FxElemMarkVisuals { Material0 = Material(m), Material1 = Material(m + 4) });
        else if (count > 1)
            visuals = Rows(ArrayAt(p + 188, count, 4), count, 4, Visual);
        else single = Visual(p + 188);
        return new FxElemDef
        {
            Flags = new FxElemFlags(I32(p)), Spawn = new(I32(p + 4), I32(p + 8)),
            SpawnRange = Range(p + 12), FadeInRange = Range(p + 20), FadeOutRange = Range(p + 28),
            SpawnFrustumCullRadius = F32(p + 36), SpawnDelayMsec = new(I32(p + 40), I32(p + 44)),
            LifeSpanMsec = new(I32(p + 48), I32(p + 52)), SpawnOrigin = Rows(p + 56, 3, 8, Range),
            SpawnOffsetRadius = Range(p + 80), SpawnOffsetHeight = Range(p + 88), SpawnAngles = Rows(p + 96, 3, 8, Range),
            AngularVelocity = Rows(p + 120, 3, 8, Range), InitialRotation = Range(p + 144), Gravity = Range(p + 152),
            ReflectionFactor = Range(p + 160), Atlas = new((FxAtlasBehavior)B(p + 168), B(p + 169), B(p + 170),
                B(p + 171), B(p + 172), B(p + 173), I16(p + 174)),
            ElemType = type, VisualCount = count, VelIntervalCount = B(p + 178), VisStateIntervalCount = B(p + 179),
            VelSamples = Rows(vel, velocities, 96, a => new FxElemVelStateSample(Velocity(a), Velocity(a + 48))),
            VisSamples = Rows(vis, states, 48, a => new FxElemVisStateSample(State(a), State(a + 24))),
            Visuals = single, VisualArray = visuals, MarkVisualArray = marks, CollBounds = new(Vec(p + 192), Vec(p + 204)),
            EffectOnImpact = new() { Name = String(p + 216) }, EffectOnDeath = new() { Name = String(p + 220) },
            EffectEmitted = new() { Name = String(p + 224) }, EmitDist = Range(p + 228), EmitDistVariance = Range(p + 236),
            Extended = ReadExtended(p + 244, type), SortOrder = B(p + 248), LightingFrac = B(p + 249),
            UseItemClip = B(p + 250), MarkFadeInEighthSeconds = B(p + 251)
        };
    }

    private FxElemExtendedDef? ReadExtended(int field, FxElemType type)
    {
        if (U32(field) == 0) return null;
        if (type == FxElemType.Trail)
        {
            int t = ArrayAt(field, 1, 36);
            int vertices = I32(t + 20), indices = I32(t + 28);
            return new FxElemExtendedDef
            {
                Kind = FxElemExtendedDefKind.Trail,
                TrailDef = new FxTrailDef
                {
                    ScrollTimeMsec = I32(t), RepeatDist = I32(t + 4), InvSplitDist = F32(t + 8),
                    InvSplitArcDist = F32(t + 12), InvSplitTime = F32(t + 16), VertCount = vertices,
                    Verts = Rows(ArrayAt(t + 24, vertices, 20), vertices, 20,
                        v => new FxTrailVertex(F32(v), F32(v + 4), F32(v + 8), F32(v + 12), F32(v + 16))),
                    IndCount = indices, Inds = Rows(ArrayAt(t + 32, indices, 2, 2), indices, 2, U16)
                }
            };
        }
        if (type == FxElemType.SparkFountain)
        {
            int s = ArrayAt(field, 1, 52);
            return new FxElemExtendedDef
            {
                Kind = FxElemExtendedDefKind.SparkFountain,
                SparkFountainDef = new(F32(s), F32(s + 4), F32(s + 8), F32(s + 12), F32(s + 16), I32(s + 20),
                    F32(s + 24), F32(s + 28), F32(s + 32), F32(s + 36), F32(s + 40), F32(s + 44), F32(s + 48))
            };
        }
        return new FxElemExtendedDef { Kind = FxElemExtendedDefKind.DefaultBytePayload,
            DefaultBytePayload = B(ArrayAt(field, 1, 1, 1)) };
    }
}
