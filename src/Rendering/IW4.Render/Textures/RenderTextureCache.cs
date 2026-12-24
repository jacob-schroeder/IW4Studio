namespace IW4.Render.Textures;

/// <summary>
/// Build-local texture cache plus the payload ownership policy selected for
/// that build. Neutral projections retain decoded RGBA payloads. Interactive
/// scenes can preserve complete authored BC chains for GPU upload.
/// </summary>
internal sealed class RenderTextureCache
{
    private readonly Dictionary<RenderTextureCacheKey, Texture> _textures = [];
    private readonly Dictionary<RenderTextureCacheKey, Texture> _prefetched = [];

    internal RenderTextureCache(
        bool preferProvenAuthoredPayloads)
    {
        PreferProvenAuthoredPayloads =
            preferProvenAuthoredPayloads;
    }

    internal bool PreferProvenAuthoredPayloads { get; }

    internal void Prefetch(RenderTextureCacheKey key, Texture texture) => _prefetched[key] = texture;

    internal Texture? TakePrefetched(RenderTextureCacheKey key) =>
        _prefetched.Remove(key, out var texture) ? texture : null;

    internal bool ContainsKey(RenderTextureCacheKey key) =>
        _textures.ContainsKey(key);

    internal bool TryGetValue(
        RenderTextureCacheKey key,
        out Texture texture) =>
        _textures.TryGetValue(key, out texture!);

    internal void Add(
        RenderTextureCacheKey key,
        Texture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        _textures.Add(key, texture);
    }
}
