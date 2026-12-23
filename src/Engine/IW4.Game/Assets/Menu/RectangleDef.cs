namespace IW4.Game.Assets.Menu;

public sealed class RectangleDef
{
    public const int SerializedSize = 20;

    public float X { get; init; }
    public float Y { get; init; }
    public float W { get; init; }
    public float H { get; init; }
    public HorizontalAlign HorzAlign { get; init; }
    public VerticalAlign VertAlign { get; init; }
    public ushort Pad12 { get; init; }
}
