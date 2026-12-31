using IW4.Game.Assets.Material;
using IW4.Game.Assets.TechniqueSet;

namespace IW4.Runtime.Assets;

internal sealed class MaterialStableArgumentResolver(MaterialAsset material)
{
    // One state record can hold 16 resolved pixel constants.
    private const int MaxResolvedPixelConstants = 16;
    private Dictionary<uint, MaterialShaderLiteralConstant>? materialConstants;

    public (ushort[] CodeIndices, ResolvedConstant[] PixelConstants) Resolve(
        MaterialPassAsset? pass,
        bool requireComplete = false,
        bool requireResolved = false)
    {
        if (pass is null || pass.StableArgCount == 0)
            return ([], []);

        Range stableRange = pass.GetArgumentRange(MaterialUpdateFrequency.Rarely);
        int start = stableRange.Start.Value;
        int requiredCount = stableRange.End.Value;
        if (requireComplete && pass.Args.Count < requiredCount)
        {
            throw new InvalidDataException(
                $"Material pass requires {requiredCount} shader arguments, but only {pass.Args.Count} are materialized.");
        }

        // StableArgCount is one byte. Only the two final slices need to escape the pass.
        Span<ushort> codeIndices = stackalloc ushort[pass.StableArgCount];
        Span<ResolvedConstant> pixelConstants = stackalloc ResolvedConstant[pass.StableArgCount];
        int codeCount = 0, pixelCount = 0;
        int end = Math.Min(requiredCount, pass.Args.Count);
        for (int index = start; index < end; index++)
        {
            MaterialShaderArgumentAsset argument = pass.Args[index];
            if (argument.Type == MaterialShaderArgumentType.CodePixelConst)
            {
                codeIndices[codeCount++] = argument.CodeConstant.SourceIndex;
                continue;
            }

            MaterialShaderLiteralConstant? value = argument.Type switch
            {
                MaterialShaderArgumentType.MaterialPixelConst => ResolveMaterialConstant(argument.MaterialNameHash),
                MaterialShaderArgumentType.LiteralPixelConst => argument.LiteralConstant,
                _ => null
            };

            bool isPixelConstant = argument.Type is
                MaterialShaderArgumentType.MaterialPixelConst or
                MaterialShaderArgumentType.LiteralPixelConst;
            if (requireResolved && isPixelConstant && !value.HasValue)
            {
                throw new InvalidDataException(
                    $"Material '{material.Info.Name}' cannot resolve stable pixel constant type " +
                    $"{argument.Type} destination {argument.Dest} raw=0x{unchecked((uint)argument.ArgumentRaw):X8}.");
            }

            if (value.HasValue)
            {
                var constant = new ResolvedConstant(argument.Dest, value.Value);
                int position = pixelCount++;
                while (position > 0 && pixelConstants[position - 1].Destination > constant.Destination)
                {
                    pixelConstants[position] = pixelConstants[position - 1];
                    position--;
                }
                pixelConstants[position] = constant;
            }
        }

        if (requireResolved && pixelCount > MaxResolvedPixelConstants)
        {
            throw new InvalidDataException(
                $"Material '{material.Info.Name}' pass resolves {pixelCount} stable pixel constants; " +
                $"the state record has capacity for {MaxResolvedPixelConstants}.");
        }

        return (codeIndices[..codeCount].ToArray(), pixelConstants[..pixelCount].ToArray());
    }

    private MaterialShaderLiteralConstant? ResolveMaterialConstant(uint nameHash)
    {
        if (materialConstants is null)
        {
            materialConstants = new Dictionary<uint, MaterialShaderLiteralConstant>(material.Constants.Count);
            foreach (MaterialConstantDef constant in material.Constants)
            {
                materialConstants.TryAdd(constant.NameHash, new MaterialShaderLiteralConstant(
                    constant.Literal.X,
                    constant.Literal.Y,
                    constant.Literal.Z,
                    constant.Literal.W));
            }
        }

        return materialConstants.TryGetValue(nameHash, out var value) ? value : null;
    }
}
