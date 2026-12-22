using IW4.Game.Assets.Localize;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Loaders.Database;
using Xunit;
using static IW4.Game.Zone.XZoneFlags;

namespace IW4.Studio.Tests;

public sealed class ZoneLifecycleTests
{
    [Fact]
    public void Retiring_the_first_provider_promotes_the_next_one_without_changing_the_slot()
    {
        using var session = new DbLoadSession();
        var first = Load(session, "common", DB_ZONE_COMMON, "shared", Entry("HUD/Title", "original"));
        var second = Load(session, "map", DB_ZONE_GAME, "shared", Entry("hud/title", "fallback"));
        var pool = session.AssetPool;
        var runtime = session.Runtime;
        var slot = Assert.Single(pool.Slots);
        Assert.Equal(2, slot.Providers.Count);
        Assert.Equal("original", Assert.IsType<LocalizeAsset>(slot.CanonicalAsset).Value);
        Assert.True(runtime.ScriptStrings.TryGetHandle("shared", out var handle));
        Assert.Contains(handle, runtime.ScriptStrings.GetZoneClaims(first.Context.ZoneOwner));
        Assert.Contains(handle, runtime.ScriptStrings.GetZoneClaims(second.Context.ZoneOwner));

        runtime.DB_FreeXZones(DB_ZONE_COMMON);

        Assert.True(first.Zone.Memory.IsReleased);
        Assert.False(second.Zone.Memory.IsReleased);
        Assert.Equal(second.Context.ZoneOwner, Assert.Single(session.ActiveZones).Handle);
        Assert.Equal(slot.Address, Assert.Single(pool.Slots).Address);
        Assert.True(pool.TryResolve<LocalizeAsset>(slot.Address.RawValue, XAssetType.Localize, out var promoted));
        Assert.Equal("fallback", promoted!.Value);
        Assert.True(pool.TryResolve<LocalizeAsset>(XAssetType.Localize, @",HUD\TITLE", out var byName));
        Assert.Same(promoted, byName);
        Assert.True(runtime.ScriptStrings.TryResolve(handle, out var text));
        Assert.Equal("shared", text);
        Assert.Empty(runtime.ScriptStrings.GetZoneClaims(first.Context.ZoneOwner));

        runtime.DB_FreeXZones(DB_ZONE_GAME);
        Assert.True(second.Zone.Memory.IsReleased);
        Assert.Empty(pool.Slots);
        Assert.False(pool.TryResolve(slot.Address.RawValue, out _));
        Assert.False(runtime.ScriptStrings.TryResolve(handle, out _));
    }

    [Fact]
    public void Failed_second_row_rolls_back_the_first_provider_and_script_strings_then_allows_retry()
    {
        bool stop = true;
        var abort = new OperationCanceledException();
        using var session = new DbLoadSession(progress =>
        {
            if (stop && progress.AssetNumber == 2) throw abort;
        });
        var original = Load(session, "common", DB_ZONE_COMMON, "keep", Entry("existing", "stay"));
        var runtime = session.Runtime;
        var slot = Assert.Single(session.AssetPool.Slots);
        long revision = session.AssetPool.Revision;
        var entries = new[] { Entry("first", "1"), Entry("second", "2") };

        var error = Assert.Throws<OperationCanceledException>(() =>
            Load(session, "map", DB_ZONE_GAME, "temporary", entries));
        Assert.Same(abort, error);
        Assert.Equal(revision, session.AssetPool.Revision);
        Assert.Equal(slot.Address, Assert.Single(session.AssetPool.Slots).Address);
        Assert.Equal(original.Context.ZoneOwner, Assert.Single(session.ActiveZones).Handle);
        Assert.Same(original, Assert.Single(session.LoadHistory));
        Assert.Null(runtime.StagedZone);
        Assert.False(runtime.IsFaulted);
        Assert.True(runtime.ScriptStrings.TryGetHandle("keep", out _));
        Assert.False(runtime.ScriptStrings.TryGetHandle("temporary", out _));

        stop = false;
        Load(session, "map", DB_ZONE_GAME, "temporary", entries);
        Assert.Equal(3, session.AssetPool.Slots.Count);
        Assert.True(runtime.ScriptStrings.TryGetHandle("temporary", out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Batch_defers_memory_release_and_keeps_only_the_committed_zone(bool commit)
    {
        using var session = new DbLoadSession();
        var runtime = session.Runtime;
        var first = Load(session, "before", DB_ZONE_GAME, "old", Entry("original", "1"));
        LoadedXZone replacement;
        using (var batch = runtime.BeginBatchTransaction())
        {
            runtime.DB_FreeXZones(DB_ZONE_GAME);
            Assert.Empty(runtime.Zones);
            Assert.False(first.Zone.Memory.IsReleased);
            replacement = Load(session, "after", DB_ZONE_GAME, "new", Entry("replacement", "2"));
            if (commit) batch.Commit();
        }

        var kept = commit ? replacement : first;
        var dropped = commit ? first : replacement;
        Assert.Same(kept.Zone, Assert.Single(runtime.Zones).Zone);
        Assert.False(kept.Zone.Memory.IsReleased);
        Assert.True(dropped.Zone.Memory.IsReleased);
        Assert.True(runtime.ScriptStrings.TryGetHandle(commit ? "new" : "old", out _));
        Assert.False(runtime.ScriptStrings.TryGetHandle(commit ? "old" : "new", out _));
        Assert.Equal(commit ? "replacement" : "original", Assert.Single(session.AssetPool.Slots).Name);
    }

    [Fact]
    public void Aborted_pool_transaction_restores_both_asset_address_and_allocator_state()
    {
        using var session = new DbLoadSession();
        var pool = session.AssetPool;
        var staging = new XBlockAddress(XFileBlockType.TEMP, 32);
        var asset = new LocalizeAsset { Name = "retry", RuntimeAddress = staging };
        XAssetPoolAddress address;
        using (pool.BeginTransaction())
        {
            address = pool.DB_AddXAsset(XAssetType.Localize, asset.Name, asset, staging,
                new byte[LocalizeAsset.SerializedSize], out _).Address;
            Assert.Equal(address, asset.RuntimeAddress?.AssetPoolAddress);
            Assert.Throws<InvalidOperationException>(() => pool.BeginTransaction());
        }
        Assert.Empty(pool.Slots);
        Assert.Equal(staging, asset.RuntimeAddress?.BlockAddress);
        Assert.Equal(staging, asset.StagingAddress);
        using var retry = pool.BeginTransaction();
        var committed = pool.DB_AddXAsset(XAssetType.Localize, asset.Name, asset, staging,
            new byte[LocalizeAsset.SerializedSize], out _);
        retry.Commit();
        Assert.Equal(address, committed.Address);
        Assert.Equal(address, asset.RuntimeAddress?.AssetPoolAddress);
    }

    private static LocalizeAsset Entry(string name, string value) => new() { Name = name, Value = value };

    private static LoadedXZone Load(DbLoadSession session, string name, XZoneFlags flags, string scriptString,
        params LocalizeAsset[] entries)
    {
        var pool = new LinkAssetPool(entries.Select(entry => new LinkAssetProviderSource(entry)));
        var roots = entries.Select(entry => new LinkRoot(entry.Name!, XAssetType.Localize,
            LinkRootIntent.Owned, AssetKey.FromDefinition(entry), entry.Name, null));
        var bytes = AssetPackageFixture.FastFile(new ZoneLinkRequest(pool, roots, 1, 1, [scriptString]));
        return session.DB_LoadXZone(bytes, bytes.Length, name + ".ff", flags);
    }
}
