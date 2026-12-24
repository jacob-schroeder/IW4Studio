using IW4.Linker.Contracts;
using IW4.Loaders.Database;

namespace IW4.Linker.Capture;

// Keep import identities stable across translations without retaining the
// relocation index after provider plans have consumed it.
internal sealed class ZoneObjectImportCache
{
    private WeakReference<ZoneObjectImport>? current;

    public LinkAssetImportIdentityScope IdentityScope { get; } = new();

    public ZoneObjectImport GetOrCreate(ZoneObjectObservation observation,
        Func<ZoneObjectObservation, LinkAssetImportIdentityScope, ZoneObjectImport> build)
    {
        lock (this)
        {
            if (current is not null && current.TryGetTarget(out var existing)) return existing;
            var import = build(observation, IdentityScope);
            current = new(import);
            return import;
        }
    }
}
