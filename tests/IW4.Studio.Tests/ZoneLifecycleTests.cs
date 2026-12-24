using System.Runtime.InteropServices;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.Localize;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Loaders.Database;
using IW4.Runtime.Assets;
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
    public void Rolling_back_multiple_retirements_restores_provider_order_and_shared_string_claims()
    {
        using var session = new DbLoadSession();
        var common = Load(session, "common", DB_ZONE_COMMON, "shared", Entry("HUD/Title", "first"));
        var ui = Load(session, "ui", DB_ZONE_UI, "shared", Entry("hud/title", "second"));
        var map = Load(session, "map", DB_ZONE_GAME, "shared", Entry("hud/title", "third"));
        var runtime = session.Runtime;
        var pool = session.AssetPool;
        var address = Assert.Single(pool.Slots).Address;
        Assert.True(runtime.ScriptStrings.TryGetHandle("shared", out var shared));
        var originalClaims = runtime.ScriptStrings.GetZoneClaims(ui.Context.ZoneOwner);
        Assert.Contains(shared, originalClaims);
        Assert.Equal(shared, runtime.ScriptStrings.Intern("shared", ScriptStringUser.XZone, ui.Context.ZoneOwner).Handle);
        Assert.Equal(originalClaims, runtime.ScriptStrings.GetZoneClaims(ui.Context.ZoneOwner));
        using (runtime.BeginBatchTransaction())
        {
            runtime.DB_FreeXZones(DB_ZONE_COMMON | DB_ZONE_UI);
            Assert.Equal(map.Context.ZoneOwner, Assert.Single(pool.Slots).ActiveProvider.Owner);
            Assert.Empty(runtime.ScriptStrings.GetZoneClaims(ui.Context.ZoneOwner));
            Assert.False(common.Zone.Memory.IsReleased);
        }

        var restored = Assert.Single(pool.Slots);
        Assert.Equal(address, restored.Address);
        Assert.Equal(new[] { common.Context.ZoneOwner, ui.Context.ZoneOwner, map.Context.ZoneOwner },
            restored.Providers.Select(provider => provider.Owner));
        Assert.True(pool.TryResolve<LocalizeAsset>(XAssetType.Localize, @"hud\title", out var winner));
        Assert.Equal("first", winner?.Value);
        Assert.Contains(shared, runtime.ScriptStrings.GetZoneClaims(ui.Context.ZoneOwner));
        runtime.DB_FreeXZones(DB_ZONE_GAME | DB_ZONE_COMMON);
        Assert.True(runtime.ScriptStrings.TryResolve(shared, out var text));
        Assert.Equal("shared", text);
        Assert.Equal(ui.Context.ZoneOwner, Assert.Single(pool.Slots).ActiveProvider.Owner);
        runtime.ScriptStrings.Intern("shared", ScriptStringUser.XZone, ui.Context.ZoneOwner);
        runtime.DB_FreeXZones(DB_ZONE_UI);
        Assert.False(runtime.ScriptStrings.TryResolve(shared, out _));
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

    [Fact]
    public void Canonical_header_write_preserves_provider_native_window_prior_entry_and_rollback_snapshot()
    {
        var pool = new XAssetPool();
        var material = new MaterialAsset
        {
            Info = new MaterialInfo { Name = "material/copy-on-write", SortKey = MaterialSortKey.Opaque }
        };
        var staging = new XBlockAddress(XFileBlockType.TEMP, 0);
        byte[] sourceHeader = new byte[MaterialAsset.SerializedSize];
        byte[] sourceWindow = new byte[MaterialAsset.SerializedSize];
        sourceWindow[8] = 0x7f;
        var before = pool.DB_AddXAsset(XAssetType.Material, material.Info.Name!, material, staging,
            sourceHeader, out _, nativePoolCopyBytes: sourceWindow);
        var provider = Assert.Single(pool.Slots).ActiveProvider;

        Assert.True(MemoryMarshal.TryGetArray(provider.HeaderBytes, out var providerHeader));
        Assert.True(MemoryMarshal.TryGetArray(before.HeaderBytes, out var priorHeader));
        Assert.Same(providerHeader.Array, priorHeader.Array);
        Assert.True(MemoryMarshal.TryGetArray(provider.NativePoolCopyBytes, out var providerWindow));
        Assert.True(MemoryMarshal.TryGetArray(before.NativePoolCopyBytes, out var priorWindow));
        Assert.Same(providerWindow.Array, priorWindow.Array);

        using (pool.BeginTransaction())
        {
            MaterialPostLoadProcessor.RebuildDrawSurfs(pool);
            var changed = Assert.Single(pool.Entries);
            Assert.NotEqual(before.HeaderBytes.ToArray(), changed.HeaderBytes.ToArray());
            Assert.Equal(sourceHeader, provider.HeaderBytes.ToArray());
            Assert.Equal(sourceHeader, before.HeaderBytes.ToArray());
            Assert.Equal(sourceWindow, changed.NativePoolCopyBytes.ToArray());
            Assert.Equal(sourceWindow, provider.NativePoolCopyBytes.ToArray());
        }

        var restored = Assert.Single(pool.Entries);
        Assert.Equal(before.HeaderBytes.ToArray(), restored.HeaderBytes.ToArray());
        Assert.Equal(sourceWindow, restored.NativePoolCopyBytes.ToArray());
        sourceHeader[0] = 1;
        sourceWindow[0] = 2;
        Assert.Equal(0, provider.HeaderBytes.Span[0]);
        Assert.Equal(0, provider.NativePoolCopyBytes.Span[0]);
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
