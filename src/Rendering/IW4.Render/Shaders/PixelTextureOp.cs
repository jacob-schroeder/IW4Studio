namespace IW4.Render.Shaders;

internal readonly record struct PixelTextureOp(
    int TextureUnit,
    int InstructionIndex,
    RsxFragmentOperand CoordinateOperand,
    RsxFragmentInputAttribute EncodedSourceAttribute);
