namespace IW4.Game.Assets.Menu;

public sealed class ExpressionSupportingData
{
    public const int SerializedSize = 0x18;

    public ExpressionSupportingData() : this(new(), new(), new()) { }

    internal ExpressionSupportingData(UIFunctionList functions, StaticDvarList dvars, StringList strings)
    {
        UiFunctions = functions;
        StaticDvarList = dvars;
        UiStrings = strings;
    }

    public UIFunctionList UiFunctions { get; init; }
    /// <summary>Static dvar rows associated with this supporting-data root.</summary>
    public StaticDvarList StaticDvarList { get; set; }
    public StringList UiStrings { get; init; }
}
