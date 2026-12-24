using System.Buffers;
using System.Numerics;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Material;
using IW4.Runtime.Assets.Images;

using IW4.Render.Assets;
using IW4.Render.Geometry;
using IW4.Render.Materials;
using IW4.Render.Techniques;
using IW4.Render.Textures;
using IW4.Render.UI;

namespace IW4.Render.SceneBuilding;

public sealed partial class MapSceneBuilder
{
    internal static OutdoorLookup? BuildOutdoorLookup(
        GfxWorldAsset? world, RenderAssetLookup lookup,
        IGfxImagePayloadResolver imageStreams,
        RenderTextureCache textureCache,
        HashSet<RenderTextureCacheKey> failedTextureCacheKeys,
        ref int decodedTextureCount,
        ref int skippedTextureCount)
    {
        if (world?.OutdoorLookupMatrix is not { Count: 16 } rows || rows.Any(value => !float.IsFinite(value)))
            return null;
        GfxImageAsset? seed = world.OutdoorImage ?? lookup.ResolveImage(world.OutdoorImagePointer.Untyped);
        if (seed is null || !lookup.TryResolveCanonicalImage(seed, out GfxImageAsset? image))
            return null;

        // R_InitCodeImages sets source 14 to linear filtering with U/V clamp.
        const MaterialSamplerState sampler = MaterialSamplerState.FilterLinear |
            MaterialSamplerState.ClampU | MaterialSamplerState.ClampV;
        if (!TryDecodeTexture(image, sampler, imageStreams, textureCache,
            failedTextureCacheKeys, true, ref decodedTextureCount,
            ref skippedTextureCount, out Texture? texture) || texture is null)
            return null;

        return new OutdoorLookup(texture, new Matrix4x4(
            rows[0], rows[1], rows[2], rows[3],
            rows[4], rows[5], rows[6], rows[7],
            rows[8], rows[9], rows[10], rows[11],
            rows[12], rows[13], rows[14], rows[15]));
    }

    private static Texture? DecodeSunTexture(
        MaterialAsset? material,
        MapRenderWorldSceneSource source,
        IGfxImagePayloadResolver imageStreams,
        RenderTextureCache textureCache,
        HashSet<RenderTextureCacheKey> failedTextureCacheKeys,
        ref int decodedTextureCount,
        ref int skippedTextureCount)
    {
        RenderAssetLookup lookup = source.AssetLookup;
        if (material?.Info.Name is not { Length: > 0 } name ||
            !lookup.TryResolveCanonicalMaterialTechniqueBinding(name, source.AssetPoolRevisionAtConstruction, out var binding))
            return null;

        // Both stock sun quads use the additive, texture-times-vertex-color variant.
        const int slot = UiMaterialDrawPlanner.TechniqueSlot;
        var technique = binding.TechniqueSlots.FirstOrDefault(row => row.Index == slot)?.Technique;
        if (technique is not { Name: UiMaterialDrawPlanner.TechniqueName, Passes.Count: 1 } ||
            !RenderStateDecoder.TryDecode(binding.Material, slot, lookup, out RenderState state) ||
            state is not { BlendEnabled: true, BlendEquationRgb: RsxBlendEquation.Add,
                BlendSourceRgb: RsxBlendFactor.One, BlendDestinationRgb: RsxBlendFactor.One })
            return null;

        if (!MaterialTextureResolver.TryResolve(binding.Material, lookup, EditorMaterialTextureRoleClassifier.BaseColorHash,
                requireColor: false, out var row, out var image) || row is null || image is null)
            return null;

        return TryDecodeTexture(image, row.SamplerState, imageStreams, textureCache, failedTextureCacheKeys,
            includeAuthoredMipChain: true, ref decodedTextureCount, ref skippedTextureCount, out Texture? texture) &&
            texture is { Target: TextureTarget.Texture2D } ? texture : null;
    }

    internal static IReadOnlyList<SkySourceCandidate> SelectSkySources(GfxWorldAsset gfxMap)
    {
        var candidates = new List<SkySourceCandidate>(gfxMap.Skies.Count);
        for (int skyIndex = 0; skyIndex < gfxMap.Skies.Count; skyIndex++)
        {
            GfxSky sky = gfxMap.Skies[skyIndex];
            if (sky.SkyImage is null)
                continue;

            candidates.Add(new SkySourceCandidate(
                skyIndex,
                MapRenderSkySource.GfxSky,
                sky.SkyStartSurfs.ToArray(),
                sky.SkyImage,
                sky.SamplerState));
        }

        return candidates;
    }

    private static bool TryBuildSkyGeometry(
        GfxWorldAsset gfxMap,
        IReadOnlyList<PreparedWorldSurfaceGeometry> preparedWorldSurfaces,
        IReadOnlyList<int> skyStartSurfPositions,
        out int[] validSkyStartSurfPositions,
        out int[] resolvedSurfaceIndices,
        out float[] vertices,
        out uint[] indices)
    {
        ArgumentNullException.ThrowIfNull(preparedWorldSurfaces);
        if (preparedWorldSurfaces.Count != gfxMap.Dpvs.Surfaces.Count)
        {
            throw new ArgumentException(
                "Prepared world surface geometry count does not match the world.",
                nameof(preparedWorldSurfaces));
        }

        return TryBuildSkyGeometry(
            gfxMap,
            skyStartSurfPositions,
            surfaceIndex => preparedWorldSurfaces[surfaceIndex],
            out validSkyStartSurfPositions,
            out resolvedSurfaceIndices,
            out vertices,
            out indices);
    }

    private static bool TryBuildSkyGeometry(
        GfxWorldAsset gfxMap,
        IReadOnlyList<int> skyStartSurfPositions,
        Func<int, PreparedWorldSurfaceGeometry> resolvePreparedSurface,
        out int[] validSkyStartSurfPositions,
        out int[] resolvedSurfaceIndices,
        out float[] vertices,
        out uint[] indices)
    {
        var validStarts = new List<int>();
        var resolvedSurfaces = new List<int>();
        var vertexBuffer = new List<float>();
        var indexBuffer = new List<uint>();
        RenderBounds ignoredBounds = RenderBounds.Empty;

        foreach (int skyStartSurfPosition in skyStartSurfPositions.Distinct())
        {
            if (skyStartSurfPosition < 0 || skyStartSurfPosition >= gfxMap.Dpvs.SortedSurfIndex.Count)
                continue;

            int surfaceIndex = gfxMap.Dpvs.SortedSurfIndex[skyStartSurfPosition];
            if (surfaceIndex < 0 || surfaceIndex >= gfxMap.Dpvs.Surfaces.Count)
                continue;

            int triangleCount = AddSolidSurface(
                resolvePreparedSurface(surfaceIndex),
                Vector3.Zero,
                vertexBuffer,
                indexBuffer,
                Vector3.Zero,
                includeInBounds: false,
                ref ignoredBounds,
                out _,
                out _,
                out _);
            if (triangleCount == 0)
                continue;

            validStarts.Add(skyStartSurfPosition);
            resolvedSurfaces.Add(surfaceIndex);
        }

        validSkyStartSurfPositions = validStarts.ToArray();
        resolvedSurfaceIndices = resolvedSurfaces.ToArray();
        vertices = vertexBuffer.ToArray();
        indices = indexBuffer.ToArray();
        return indices.Length > 0;
    }

    private static IReadOnlyList<MapRenderSky> BuildSkySubmissions(
        GfxWorldAsset gfxMap,
        IReadOnlyList<PreparedWorldSurfaceGeometry> preparedWorldSurfaces,
        RenderAssetLookup lookup,
        IGfxImagePayloadResolver imageStreams,
        RenderTextureCache textureCache,
        HashSet<RenderTextureCacheKey> failedTextureCacheKeys,
        ref int decodedTextureCount,
        ref int skippedTextureCount)
    {
        var submissions = new List<MapRenderSky>();
        foreach (SkySourceCandidate candidate in SelectSkySources(gfxMap))
        {
            int[] requestedSkyStartSurfPositions = candidate.SkyStartSurfPositions.Count > 0
                ? candidate.SkyStartSurfPositions.Distinct().ToArray()
                : gfxMap.Dpvs.SortedSurfIndex
                    .Select((surfaceIndex, sortedIndex) => new { surfaceIndex = (int)surfaceIndex, sortedIndex })
                    .Where(entry =>
                        entry.surfaceIndex >= 0 &&
                        entry.surfaceIndex < gfxMap.Dpvs.Surfaces.Count &&
                        IsSkyMaterial(
                            gfxMap.Dpvs.Surfaces[entry.surfaceIndex].Material ??
                            lookup.ResolveMaterial(gfxMap.Dpvs.Surfaces[entry.surfaceIndex].MaterialPointer),
                            lookup))
                    .Select(entry => entry.sortedIndex)
                    .ToArray();
            if (!TryBuildSkyGeometry(
                    gfxMap,
                    preparedWorldSurfaces,
                    requestedSkyStartSurfPositions,
                    out int[] validSkyStartSurfPositions,
                    out int[] resolvedSurfaceIndices,
                    out float[] vertices,
                    out uint[] indices) ||
                !TryDecodeSkyTexture(
                    candidate,
                    imageStreams,
                    textureCache,
                    failedTextureCacheKeys,
                    ref decodedTextureCount,
                    ref skippedTextureCount,
                    out Texture? texture) ||
                texture is null)
            {
                continue;
            }

            submissions.Add(new MapRenderSky(
                candidate.WorldSkyIndex,
                candidate.Source,
                validSkyStartSurfPositions,
                resolvedSurfaceIndices,
                texture,
                vertices,
                indices));
        }

        return submissions;
    }

    private static bool TryDecodeSkyTexture(
        SkySourceCandidate candidate,
        IGfxImagePayloadResolver imageStreams,
        RenderTextureCache textureCache,
        HashSet<RenderTextureCacheKey> failedTextureCacheKeys,
        ref int decodedTextureCount,
        ref int skippedTextureCount,
        out Texture? texture)
    {
        GfxImageAsset image = candidate.Image;
        RenderTextureCacheKey cacheKey =
            RenderTextureCacheKey.SkyCube(image, candidate.SamplerState);
        if (textureCache.TryGetValue(cacheKey, out texture))
            return true;
        if (failedTextureCacheKeys.Contains(cacheKey))
        {
            texture = null;
            return false;
        }

        DecodedCubeTexture? decoded = null;
        var authoredSubresources =
            new List<TextureAuthoredSubresource>();
        string authoredFormat = GfxImageDecoder.DescribeFormat(image.Format);
        if (imageStreams.TryResolveMipPayloads(
                image,
                out IReadOnlyList<GfxImagePayload> streamMips,
                out _))
        {
            for (int streamMipIndex = 0;
                 streamMipIndex < streamMips.Count;
                 streamMipIndex++)
            {
                GfxImagePayload streamMip = streamMips[streamMipIndex];
                // Each PS3 image-package part stores one complete cubemap level
                // in layer order. Retain every complete authored level even
                // when the RGBA compatibility decoder cannot consume it.
                if (AuthoredTexturePayloadCapture.TryCaptureCube(
                        image,
                        streamMip.Payload,
                        streamMip.Width,
                        streamMip.Height,
                        mipCount: 1,
                        firstMipLevel: streamMipIndex,
                        authoredFormat,
                        out IReadOnlyList<TextureAuthoredSubresource>
                            capturedMip))
                {
                    authoredSubresources.AddRange(capturedMip);
                }
            }

            bool completeProvenAuthored =
                streamMips.Count > 0 &&
                authoredSubresources.Count ==
                    checked(streamMips.Count * 6) &&
                AuthoredTexturePayloadCapture
                    .IsCompleteProvenChain(
                        authoredSubresources,
                        TextureTarget.TextureCube,
                        streamMips[0].Width,
                        streamMips[0].Height);
            if (!(textureCache.PreferProvenAuthoredPayloads &&
                  completeProvenAuthored))
            {
                var decodedStreamMips =
                    new List<DecodedCubeTexture>(
                        streamMips.Count);
                bool decodedMipChainOpen = true;
                for (int streamMipIndex = 0;
                     streamMipIndex < streamMips.Count;
                     streamMipIndex++)
                {
                    GfxImagePayload streamMip =
                        streamMips[streamMipIndex];
                    if (decodedMipChainOpen &&
                    CubeTextureDecoder.TryDecode(
                        image,
                        streamMip.Payload,
                        streamMip.Width,
                        streamMip.Height,
                        mipCount: 1,
                        out DecodedCubeTexture decodedStreamMip,
                        out _))
                    {
                        decodedStreamMips.Add(decodedStreamMip);
                    }
                    else
                    {
                        decodedMipChainOpen = false;
                    }
                }

                if (decodedStreamMips.Count > 0)
                {
                    DecodedCubeTexture topStreamMip =
                        decodedStreamMips[0];
                    decoded = new DecodedCubeTexture(
                        topStreamMip.Name,
                        topStreamMip.Format,
                        decodedStreamMips.Any(
                            mip => mip.HasTransparency),
                        Enumerable.Range(0, 6)
                            .Select(faceIndex =>
                                (IReadOnlyList<TextureMip>)
                                decodedStreamMips
                                    .SelectMany(
                                        mip =>
                                            mip.Faces[faceIndex])
                                    .ToArray())
                            .ToArray());
                }
            }
        }
        else if (image.PayloadBytes.Count > 0)
        {
            if (AuthoredTexturePayloadCapture.TryCaptureCube(
                    image,
                    image.PayloadBytes,
                    image.Width,
                    image.Height,
                    Math.Max(1, (int)image.LevelCount),
                    firstMipLevel: 0,
                    authoredFormat,
                    out IReadOnlyList<TextureAuthoredSubresource>
                        capturedInline))
            {
                authoredSubresources.AddRange(capturedInline);
            }
            bool completeProvenAuthored =
                AuthoredTexturePayloadCapture
                    .IsCompleteProvenChain(
                        authoredSubresources,
                        TextureTarget.TextureCube,
                        image.Width,
                        image.Height);
            if (!(textureCache.PreferProvenAuthoredPayloads &&
                  completeProvenAuthored) &&
                CubeTextureDecoder.TryDecode(
                    image,
                    image.PayloadBytes,
                    image.Width,
                    image.Height,
                    Math.Max(1, (int)image.LevelCount),
                    out DecodedCubeTexture inlineDecoded,
                    out _))
            {
                decoded = inlineDecoded;
            }
        }

        TextureAuthoredSubresource? authoredTop =
            authoredSubresources.FirstOrDefault(value =>
                value.FaceOrdinal == 0 && value.MipLevel == 0);
        bool canPublishAuthoredOnly =
            textureCache.PreferProvenAuthoredPayloads &&
            authoredTop is not null &&
            AuthoredTexturePayloadCapture
                .IsCompleteProvenChain(
                    authoredSubresources,
                    TextureTarget.TextureCube,
                    authoredTop.Width,
                    authoredTop.Height);
        if (decoded is null && !canPublishAuthoredOnly)
        {
            failedTextureCacheKeys.Add(cacheKey);
            skippedTextureCount++;
            texture = null;
            return false;
        }

        IReadOnlyList<TextureCubeFace>? faces = decoded?.Faces
            .Select(face => new TextureCubeFace(
                face[0].PixelBytes,
                face.Skip(1).ToArray()))
            .ToArray();
        TextureMip? top = decoded?.Faces[0][0];
        texture = new Texture(
            decoded?.Name ?? image.Name ?? "unnamed_cube",
            top?.Width ?? authoredTop!.Width,
            top?.Height ?? authoredTop!.Height,
            decoded?.Format ?? authoredFormat,
            (byte)candidate.SamplerState,
            RsxSamplerDecoder.Decode(
                candidate.SamplerState,
                image.MinLodControl,
                image.UseSrgbReads),
            RsxTextureCommandBuilder.FromImage(image),
            decoded?.HasTransparency ?? true,
            top?.PixelBytes ?? [],
            faces is null ? [] : faces[0].MipLevels,
            TextureTarget.TextureCube,
            faces,
            authoredSubresources);
        textureCache.Add(cacheKey, texture);
        if (decoded is null)
            skippedTextureCount++;
        else
            decodedTextureCount++;
        return true;
    }

    private static bool TryDecodeTexture(
        GfxImageAsset image,
        byte samplerState,
        IGfxImagePayloadResolver imageStreams,
        RenderTextureCache textureCache,
        HashSet<RenderTextureCacheKey> failedTextureCacheKeys,
        bool includeAuthoredMipChain,
        ref int decodedTextureCount,
        ref int skippedTextureCount,
        out Texture? texture)
    {
        RenderTextureDecodeRequest request =
            RenderTextureDecodeRequest.Create(
                image,
                samplerState,
                includeAuthoredMipChain);
        RenderTextureCacheKey key = request.Key;
        if (textureCache.TryGetValue(key, out Texture? cachedTexture))
        {
            texture = cachedTexture;
            return true;
        }

        if (failedTextureCacheKeys.Contains(key))
        {
            texture = null;
            return false;
        }

        Texture? decodedTexture = textureCache.TakePrefetched(key);
        if (decodedTexture is null)
        {
            var result = RenderTextureDecodeBatch.Decode(request, imageStreams, textureCache.PreferProvenAuthoredPayloads);
            result.Exception?.Throw();
            decodedTexture = result.Texture;
        }
        if (decodedTexture is null)
        {
            failedTextureCacheKeys.Add(key);
            skippedTextureCount++;
            texture = null;
            return false;
        }

        texture = decodedTexture;
        textureCache.Add(key, decodedTexture);
        if (decodedTexture.HasCompleteDecodedRgbaPayload)
            decodedTextureCount++;
        else
            skippedTextureCount++;
        return true;
    }

    private static bool TryDecodeTexture(
        GfxImageAsset image,
        MaterialSamplerState samplerState,
        IGfxImagePayloadResolver imageStreams,
        RenderTextureCache textureCache,
        HashSet<RenderTextureCacheKey> failedTextureCacheKeys,
        bool includeAuthoredMipChain,
        ref int decodedTextureCount,
        ref int skippedTextureCount,
        out Texture? texture) =>
        TryDecodeTexture(
            image,
            (byte)samplerState,
            imageStreams,
            textureCache,
            failedTextureCacheKeys,
            includeAuthoredMipChain,
            ref decodedTextureCount,
            ref skippedTextureCount,
            out texture);
}
