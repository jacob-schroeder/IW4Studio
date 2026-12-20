using IW4.Game.Assets.MapEnts;

namespace MapConverter.Game.IW4.PC.Readers;

internal sealed partial class Iw4PcZone
{
    private MapEntsAsset ReadMapEnts(int p)
    {
        var name = String(p);
        int entityCount = I32(p + 8);
        int entity = ArrayAt(p + 4, entityCount, 1, 1);
        int models = ArrayAt(p + 0x10, checked((int)U32(p + 0xC)), 8);
        int hulls = ArrayAt(p + 0x18, checked((int)U32(p + 0x14)), 0x20);
        int slabs = ArrayAt(p + 0x20, checked((int)U32(p + 0x1C)), 0x14);
        int stageCount = B(p + 0x28);
        int stages = ArrayAt(p + 0x24, stageCount, 0x14);
        var stageRows = new Stage[stageCount];
        for (int i = 0; i < stageRows.Length; i++)
        {
            int s = stages + i * 0x14;
            stageRows[i] = new Stage
            {
                StageName = String(s), Origin = Vec(s + 4), TriggerIndex = U16(s + 0x10),
                SunPrimaryLightIndex = B(s + 0x12), Pad13 = B(s + 0x13)
            };
        }

        var modelRows = new TriggerModel[checked((int)U32(p + 0xC))];
        for (int i = 0; i < modelRows.Length; i++)
        {
            int m = models + i * 8;
            modelRows[i] = new TriggerModel { Contents = I32(m), HullCount = U16(m + 4), FirstHull = U16(m + 6) };
        }
        var hullRows = new TriggerHull[checked((int)U32(p + 0x14))];
        for (int i = 0; i < hullRows.Length; i++)
        {
            int h = hulls + i * 0x20;
            hullRows[i] = new TriggerHull { Bounds = BoundsAt(h), Contents = I32(h + 0x18), SlabCount = U16(h + 0x1C), FirstSlab = U16(h + 0x1E) };
        }
        var slabRows = new TriggerSlab[checked((int)U32(p + 0x1C))];
        for (int i = 0; i < slabRows.Length; i++)
        {
            int s = slabs + i * 0x14;
            slabRows[i] = new TriggerSlab { Dir = Vec(s), MidPoint = F32(s + 0xC), HalfSize = F32(s + 0x10) };
        }
        var bytes = entity == 0 ? [] : Bytes(entity, entityCount).ToArray();
        return new MapEntsAsset
        {
            Name = name, NumEntityChars = entityCount, EntityStringBytes = bytes,
            EntityString = System.Text.Encoding.Latin1.GetString(bytes).TrimEnd('\0'),
            Trigger = new MapTriggers { Count = U32(p + 0xC), Models = modelRows,
                HullCount = U32(p + 0x14), Hulls = hullRows, SlabCount = U32(p + 0x1C), Slabs = slabRows },
            StageCount = (byte)stageCount, Stages = stageRows, Pad29To2B = Bytes(p + 0x29, 3).ToArray()
        };
    }
}
