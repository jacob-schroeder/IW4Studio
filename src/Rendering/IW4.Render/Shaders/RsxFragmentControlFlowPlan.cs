namespace IW4.Render.Shaders;

internal readonly record struct RsxFragmentControlFlowPlan(
    int InstructionIndex,
    int CloseOffset,
    bool NegateCondition);
