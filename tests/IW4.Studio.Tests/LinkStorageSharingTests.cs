using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using IW4.Game.Assets.Sound;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Linker.Linking;
using IW4.Loaders.Database;
using IW4.Studio.Documents;
using Xunit;

namespace IW4.Studio.Tests;

public sealed class LinkStorageSharingTests
{
    [Fact]
    public void Unchanged_imported_sound_payload_shares_the_captured_tape()
    {
        byte[] payload = Enumerable.Range(0, 8192).Select(index => (byte)index).ToArray();
        var sound = Sound(payload);
        byte[] fastFile = AssetPackageFixture.FastFile([sound], [sound]);
        using var session = new DbLoadSession();
        var zone = session.DB_LoadXZone(fastFile, fastFile.Length, "shared_sound.ff", XZoneFlags.DB_ZONE_GAME);

        LinkAssetPool pool = session.FreezeLinkAssetPool(zone);
        ReadOnlyMemory<byte> template = PhysicalDataTemplate(Assert.Single(pool.Providers));
        Assert.True(MemoryMarshal.TryGetArray(zone.DecodedZone, out var decoded));
        Assert.True(MemoryMarshal.TryGetArray(template, out var shared));
        Assert.Same(decoded.Array, shared.Array);
        Assert.Equal(payload, template.ToArray());

        var request = new ZoneLinkRequest(pool, zone.FreezeLinkRoots(), zone.Header.LanguageMask,
            zone.Header.SelectedLanguageMask, zone.Context.ZoneScriptStrings.UnreferencedValues);
        var linked = new ZoneLinker().Link(request);
        Assert.True(linked.Succeeded, string.Join(Environment.NewLine, linked.Errors));
        Assert.True(linked.DecodedBytes!.Value.Span.IndexOf(payload) >= 0);
    }

    [Fact]
    public void Changed_imported_sound_payload_detaches_without_changing_the_captured_tape()
    {
        byte[] payload = Enumerable.Range(0, 8192).Select(index => (byte)index).ToArray();
        var sound = Sound(payload);
        byte[] fastFile = AssetPackageFixture.FastFile([sound], [sound]);
        using var session = new DbLoadSession();
        var zone = session.DB_LoadXZone(fastFile, fastFile.Length, "changed_sound.ff", XZoneFlags.DB_ZONE_GAME);
        var loaded = Assert.IsType<LoadedSound>(Assert.Single(zone.LoadedAssets).Asset);
        byte[] originalTape = zone.DecodedZone.ToArray();
        loaded.PhysicalData![0] ^= 0xff;

        LinkAssetPool pool = session.FreezeLinkAssetPool(zone);
        ReadOnlyMemory<byte> template = PhysicalDataTemplate(Assert.Single(pool.Providers));
        Assert.True(MemoryMarshal.TryGetArray(zone.DecodedZone, out var decoded));
        Assert.True(MemoryMarshal.TryGetArray(template, out var detached));
        Assert.NotSame(decoded.Array, detached.Array);
        Assert.Equal(loaded.PhysicalData, template.ToArray());
        Assert.Equal(originalTape, zone.DecodedZone.ToArray());

        var request = new ZoneLinkRequest(pool, zone.FreezeLinkRoots(), zone.Header.LanguageMask,
            zone.Header.SelectedLanguageMask, zone.Context.ZoneScriptStrings.UnreferencedValues);
        var linked = new ZoneLinker().Link(request);
        Assert.True(linked.Succeeded, string.Join(Environment.NewLine, linked.Errors));
        Assert.True(linked.DecodedBytes!.Value.Span.IndexOf(template.Span) >= 0);
    }

    [Fact]
    public void Authored_sound_payload_does_not_borrow_the_callers_array()
    {
        byte[] payload = Enumerable.Range(0, 8192).Select(index => (byte)index).ToArray();
        LinkAssetPool pool = new([new LinkAssetProviderSource(Sound(payload))]);
        ReadOnlyMemory<byte> template = PhysicalDataTemplate(Assert.Single(pool.Providers));
        Assert.True(MemoryMarshal.TryGetArray(template, out var owned));
        Assert.NotSame(payload, owned.Array);

        byte original = template.Span[0];
        payload[0] ^= 0xff;
        Assert.Equal(original, template.Span[0]);
    }

    private static LoadedSound Sound(byte[] payload) => new()
    {
        Name = "test/shared_sound",
        PhysicalDataByteCount = payload.Length,
        DurationMilliseconds = 100,
        ChannelCount = 1,
        SampleRate = 22050,
        PhysicalData = payload
    };

    private static ReadOnlyMemory<byte> PhysicalDataTemplate(LinkAssetProvider provider)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static object Property(object owner, string name)
        {
            for (Type? type = owner.GetType(); type is not null; type = type.BaseType)
                if (type.GetProperty(name, flags | BindingFlags.DeclaredOnly) is { } property)
                    return property.GetValue(owner) ??
                        throw new InvalidOperationException($"{type.Name}.{name} is null.");
            throw new InvalidOperationException($"{owner.GetType().Name}.{name} was not found.");
        }

        object plan = Property(provider, "Plan");
        object root = Property(plan, "Root");
        object definition = Property(root, "Definition");
        var operations = (IEnumerable)Property(definition, "Operations");
        object physical = operations.Cast<object>().Single(operation =>
            operation.GetType().Name == "DirectStorageLinkOperation" &&
            (string)Property(operation, "FieldPath") == "LoadedSound.PhysicalData");
        object storage = Property(Property(physical, "Target"), "Storage");
        return (ReadOnlyMemory<byte>)Property(Property(storage, "Definition"), "SourceTemplate");
    }
}
