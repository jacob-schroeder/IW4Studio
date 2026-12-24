using System.Collections.Immutable;
using System.Text;

namespace IW4.Render.Shaders;

/// <summary>Supplies sampler metadata for preview materials without an authored camera-color pass.</summary>
public static class RsxGenericMaterialFallbackProgramFactory
{
    private const string VertexMarker =
        "iw4.gmf.v1";
    private const string FragmentMarker =
        "iw4.gmf.f1";

    private static readonly Lazy<RsxGenericMaterialFallbackPrograms> Cached =
        new(CreatePrograms);

    public static RsxGenericMaterialFallbackPrograms Create() => Cached.Value;

    private static RsxGenericMaterialFallbackPrograms CreatePrograms() =>
        new(CreateVertexProgram(), CreateFragmentProgram());

    private static RsxVertexProgramIr CreateVertexProgram()
    {
        byte[] bytes = CreateMarkerBytes(VertexMarker, 16);
        return new RsxVertexProgramIr(
            bytes,
            RsxVertexProgramIr.CurrentDecoderVersion,
            uploadOffset: 0,
            ImmutableArray<RsxVertexInstruction>.Empty);
    }

    private static RsxFragmentProgramIr CreateFragmentProgram()
    {
        byte[] bytes = CreateMarkerBytes(FragmentMarker, 32);
        const uint destination =
            1u | // end
            (0x0fu << 9) |
            (1u << 13) |
            ((uint)RsxFragmentOpcode.Texture << 24); // sampler destination zero
        var instruction = new RsxFragmentInstruction(
            Index: 0,
            Offset: 0,
            Dst: destination,
            Src0: 2u,
            Src1: 0,
            Src2: 0,
            OpcodeType: RsxFragmentOpcode.Texture,
            ByteCount: 32,
            Constant: null);

        return new RsxFragmentProgramIr(
            bytes,
            bytes,
            RsxFragmentProgramIr.CurrentDecoderVersion,
            RsxFragmentProgramIr.CurrentSemanticTranslationVersion,
            uploadOffset: 0,
            uploadSize: bytes.Length,
            ImmutableArray.Create(instruction),
            Array.Empty<StaticFragmentConstantPatch>(),
            Array.Empty<CodePixelConstantPatchPlan>(),
            new RsxFragmentProgramControl(
                IsValid: true,
                DescriptorOffset: 0,
                RegisterCount: 2,
                ExportPrecisionRaw: 1,
                DepthExportRaw: 0,
                ControlFlagsRaw: 0,
                EmittedControl: 0x02008400u),
            new RsxFragmentSamplerFeatureProfile(
                new HashSet<int>(),
                new HashSet<int>(),
                new HashSet<int>()),
            [
                new RsxFragmentColorExport(
                    0, true, 0, RsxFragmentWriteMask.All, "xyzw"),
                new RsxFragmentColorExport(
                    1, true, 4, RsxFragmentWriteMask.None, string.Empty),
                new RsxFragmentColorExport(
                    2, true, 6, RsxFragmentWriteMask.None, string.Empty),
                new RsxFragmentColorExport(
                    3, true, 8, RsxFragmentWriteMask.None, string.Empty)
            ]);
    }

    private static byte[] CreateMarkerBytes(string marker, int length)
    {
        byte[] markerBytes = Encoding.ASCII.GetBytes(marker);
        if (markerBytes.Length > length)
            throw new InvalidOperationException("Generic fallback marker is too long.");
        byte[] bytes = new byte[length];
        markerBytes.CopyTo(bytes, 0);
        return bytes;
    }
}
