namespace IW4.Render.Shaders;

internal readonly record struct PatchEntry(
    uint DefaultConstantOffset,
    IReadOnlyList<ushort> PatchOffsets);
