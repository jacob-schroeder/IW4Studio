namespace IW4.Game.Assets.Menu;

public sealed class MenuTransition
{
    public const int SerializedSize = 28;

    public MenuTransitionType TransitionType { get; init; }
    public int TargetField { get; init; }
    public int StartTime { get; init; }
    public float StartValue { get; init; }
    public float EndValue { get; init; }
    public float Time { get; init; }
    public MenuTransitionEndTrigger EndTriggerType { get; init; }
}
