using IW4.Game.Assets.ComWorld;
using IW4.Game.Assets.GameMap;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;

namespace MapConverter.Game.IW4.PC.Readers;

internal sealed partial class Iw4PcZone
{
    private ComWorldAsset ReadComWorld(int p)
    {
        var name = String(p);
        int count = checked((int)U32(p + 8));
        int rows = ArrayAt(p + 0xC, count, 0x44);
        var lights = new ComPrimaryLight[count];
        for (int i = 0; i < count; i++)
        {
            int l = rows + i * 0x44;
            lights[i] = new ComPrimaryLight
            {
                Type = (GfxLightType)B(l), CanUseShadowMapRaw = B(l + 1), Exponent = B(l + 2), Unused = B(l + 3),
                Color = Vec(l + 4), Dir = Vec(l + 0x10), Origin = Vec(l + 0x1C),
                Radius = F32(l + 0x28), CosHalfFovOuter = F32(l + 0x2C), CosHalfFovInner = F32(l + 0x30),
                CosHalfFovExpanded = F32(l + 0x34), RotationLimit = F32(l + 0x38),
                TranslationLimit = F32(l + 0x3C), DefName = String(l + 0x40)
            };
        }
        return new ComWorldAsset { Name = name, IsInUse = I32(p + 4), PrimaryLightCount = count, PrimaryLights = lights };
    }

    private GameWorldMpAsset ReadGameWorldMp(int p)
    {
        var name = String(p);
        int glass = ArrayAt(p + 4, 1, GGlassData.SerializedSize);
        if (glass == 0) return new GameWorldMpAsset { Name = name };
        int pieceCount = I32(glass + 4);
        int pieces = ArrayAt(glass, pieceCount, GGlassPiece.SerializedSize);
        var pieceRows = new GGlassPiece[pieceCount];
        for (int i = 0; i < pieceCount; i++)
        {
            int g = pieces + i * GGlassPiece.SerializedSize;
            pieceRows[i] = new GGlassPiece { DamageTaken = U16(g), CollapseTime = U16(g + 2),
                LastStateChangeTime = I32(g + 4), ImpactDirection = B(g + 8), ImpactPositionX = B(g + 9),
                ImpactPositionY = B(g + 10), Reserved0B = B(g + 11) };
        }
        int nameCount = I32(glass + 0xC);
        int names = ArrayAt(glass + 0x10, nameCount, GGlassName.SerializedSize);
        var nameRows = new GGlassName[nameCount];
        for (int i = 0; i < nameCount; i++)
        {
            int n = names + i * GGlassName.SerializedSize;
            string? text = String(n);
            ushort id = U16(n + 4);
            int indexCount = U16(n + 6);
            int indices = ArrayAt(n + 8, indexCount, 2, 2);
            var indexRows = new ushort[indexCount];
            for (int j = 0; j < indexCount; j++) indexRows[j] = U16(indices + 2 * j);
            nameRows[i] = new GGlassName { NameStr = text,
                Name = new ScriptStringReference(id, ScriptString(id), ScriptStringHandle.Null, default),
                PieceCount = (ushort)indexCount, PieceIndices = indexRows };
        }
        return new GameWorldMpAsset { Name = name, GlassData = new GGlassData
        {
            PieceCount = pieceCount, GlassPieces = pieceRows, DamageToWeaken = U16(glass + 8),
            DamageToDestroy = U16(glass + 10), GlassNameCount = nameCount, GlassNames = nameRows,
            Pad14To7F = Bytes(glass + 0x14, 0x6C).ToArray()
        } };
    }
}
