namespace IW4.Render.Shaders;

internal readonly record struct RuntimeInfo(
    uint ParameterCount,
    uint ParameterTableOffset,
    uint UploadSize,
    uint UploadOffset);
