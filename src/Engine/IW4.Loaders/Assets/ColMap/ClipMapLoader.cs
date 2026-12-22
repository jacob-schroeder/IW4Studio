using IW4.Game.Assets.ColMap;
using IW4.Game.IO;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Loaders.Database;

namespace IW4.Loaders.Assets.ColMap;

public sealed class ClipMapLoader
{
    readonly ClipMapAssetLoader single = new(XAssetType.ColMapSp), multi = new(XAssetType.ColMapMp);

    // ColMapSp and ColMapMp share the serialized loader.
    public ClipMapAsset LoadFromAssetPointer(FastFileCursor cursor, XPointerReference pointer,
        DbLoadExecutionContext context, XAssetType serializedType = XAssetType.ColMapMp)
    {
        var loader = serializedType switch
        {
            XAssetType.ColMapMp => multi,
            XAssetType.ColMapSp => single,
            _ => throw new ArgumentOutOfRangeException(nameof(serializedType), serializedType,
                "ClipMapLoader only accepts serialized ColMapSp or ColMapMp assets.")
        };
        return loader.LoadFromAssetPointer(cursor, pointer, context);
    }
}
