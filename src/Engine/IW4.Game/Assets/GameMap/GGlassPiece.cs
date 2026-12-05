using IW4.Game.Pointers;
using IW4.Game.Zone;

namespace IW4.Game.Assets.GameMap;

public sealed class GGlassPiece
{
    public const int SerializedSize = 0x0C;

    public int Offset { get; init; }

    // 0x00..0x07: G_GlassPiece state fields.
    public ushort DamageTaken { get; init; }
    public ushort CollapseTime { get; init; }
    public int LastStateChangeTime { get; init; }

    // 0x08: 0xFF denotes no impact direction.
    public byte ImpactDirection { get; init; }
    // 0x09..0x0A: quantized pane-local coordinates, transmitted with six bits each.
    public byte ImpactPositionX { get; init; }
    public byte ImpactPositionY { get; init; }
    public byte Reserved0B { get; init; }
}
