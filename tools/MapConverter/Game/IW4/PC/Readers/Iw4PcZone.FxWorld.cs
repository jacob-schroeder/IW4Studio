using IW4.Game.Assets.FxMap;
using IW4.Game.Math;

namespace MapConverter.Game.IW4.PC.Readers;

internal sealed partial class Iw4PcZone
{
    private static int Count(uint value) => checked((int)value);
    private Vec2 Vec2At(int p) => new(F32(p), F32(p + 4));
    private FxSpatialFrame FxFrame(int p) => new(new FxQuat(F32(p), F32(p + 4), F32(p + 8), F32(p + 12)), Vec(p + 0x10));

    private FxWorldAsset ReadFxWorld(int p)
    {
        var name = String(p);
        int g = p + 4;
        int defCount = Count(U32(g + 8));
        int defs = ArrayAt(g + 0x30, defCount, FxGlassDef.SerializedSize);
        var defRows = new FxGlassDef[defCount];
        for (int i = 0; i < defCount; i++)
        {
            int d = defs + i * FxGlassDef.SerializedSize;
            var preset = PhysPreset(d + 0x20);
            var material = Material(d + 0x18);
            var shattered = Material(d + 0x1C);
            defRows[i] = new FxGlassDef { HalfThickness = F32(d), TexVecs = [Vec2At(d + 4), Vec2At(d + 0xC)],
                Color = U32(d + 0x14), Material = material, MaterialShattered = shattered,
                PhysPreset = preset, InvHighMipRadius = F32(d + 0x24), ShatteredInvHighMipRadius = F32(d + 0x28) };
        }
        // The mutable glass arrays occupy the runtime block and have no serialized payload.
        int pieceLimit = Count(U32(g + 0xC));
        int pieceWordCount = Count(U32(g + 0x10));
        int initCount = Count(U32(g + 0x14));
        int cellCount = Count(U32(g + 0x18));
        int geoLimit = Count(U32(g + 0x24));
        Runtime(g + 0x34, checked(pieceLimit * 0x20));
        Runtime(g + 0x38, checked(pieceLimit * 0x20));
        Runtime(g + 0x3C, checked(pieceLimit * 0x24));
        Runtime(g + 0x40, checked(geoLimit * 4));
        Runtime(g + 0x44, checked(pieceWordCount * 4));
        Runtime(g + 0x48, checked(pieceWordCount * cellCount * 4));
        Runtime(g + 0x4C, ((pieceLimit + 15) / 16) * 16, 16);
        Runtime(g + 0x50, checked(pieceLimit * 12));
        Runtime(g + 0x54, checked(((pieceLimit + 3) / 4) * 16));
        int handles = ArrayAt(g + 0x58, initCount, 2, 2);
        var handleRows = new ushort[initCount];
        for (int i = 0; i < initCount; i++) handleRows[i] = U16(handles + 2 * i);
        int states = ArrayAt(g + 0x5C, initCount, FxGlassInitPieceState.SerializedSize);
        var stateRows = new FxGlassInitPieceState[initCount];
        for (int i = 0; i < initCount; i++)
        {
            int s = states + i * FxGlassInitPieceState.SerializedSize;
            stateRows[i] = new FxGlassInitPieceState { Frame = FxFrame(s), Radius = F32(s + 0x1C),
                TexCoordOrigin = Vec2At(s + 0x20), SupportMask = U32(s + 0x28), AreaX2 = F32(s + 0x2C),
                DefIndex = B(s + 0x30), VertCount = B(s + 0x31), FanDataCount = B(s + 0x32), Pad33 = B(s + 0x33) };
        }
        int geoCount = Count(U32(g + 0x2C));
        int geo = ArrayAt(g + 0x60, geoCount, 4);
        var geoRows = new FxGlassGeometryData[geoCount];
        for (int i = 0; i < geoCount; i++) geoRows[i] = new FxGlassGeometryData(U32(geo + 4 * i));
        return new FxWorldAsset { Name = name, GlassSystem = new FxGlassSystem
        {
            Time = I32(g), PrevTime = I32(g + 4), DefCount = (uint)defCount, PieceLimit = (uint)pieceLimit,
            PieceWordCount = (uint)pieceWordCount, InitPieceCount = (uint)initCount, CellCount = (uint)cellCount,
            ActivePieceCount = U32(g + 0x1C), FirstFreePiece = U32(g + 0x20),
            GeoDataLimit = (uint)geoLimit, GeoDataCount = U32(g + 0x28), InitGeoDataCount = (uint)geoCount,
            Defs = defRows, LightingHandles = handleRows, InitPieceStates = stateRows, InitGeoData = geoRows,
            NeedToCompactData = B(g + 0x64), InitCount = B(g + 0x65), Pad66 = U16(g + 0x66),
            EffectChanceAccum = F32(g + 0x68), LastPieceDeletionTime = I32(g + 0x6C)
        } };
    }
}
