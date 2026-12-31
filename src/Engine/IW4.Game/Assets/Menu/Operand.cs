using IW4.Game.Pointers;

namespace IW4.Game.Assets.Menu;

public sealed class Operand
{
    public const int SerializedSize = 0x08;

    public Operand() : this(default, new IntOperandValue(0)) { }

    internal Operand(ExpDataType dataType, OperandValue value)
    {
        DataType = dataType;
        Value = value;
    }

    public ExpDataType DataType { get; init; }
    public OperandValue Value { get; init; }
    public int EncodedValue => Value.EncodedValue;
}
