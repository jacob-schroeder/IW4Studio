using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.InteropServices;
using IW4.Game.Assets;
using IW4.Game.Assets.Localize;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.RawFile;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.IO;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Linker.Capture;
using IW4.Linker.Contracts;
using IW4.Linker.Packaging;
using IW4.Loaders.Database;
using IW4.Loaders.Database.Planning;
using IW4.Studio.Documents;
using Xunit;

namespace IW4.Studio.Tests;

public sealed class DependencyLoadingTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("IW4.DependencyLoading.");

    [Fact]
    public void Map_defers_linking_until_first_use_and_keeps_the_promoted_target_definition()
    {
        WriteMapWithSharedPreloadTitle();
        var service = new FastFileDocumentService();
        using var workspace = service.OpenWithDefaultProfile(Path("mp_dependency.ff"));
        using var session = new FastFileEditingSession(workspace);
        var request = workspace.InitialLinkRequest;
        Assert.False(PoolInitialized(request));
        var entry = Assert.Single(workspace.AssetCatalog.TargetEntries);
        Assert.True(entry.ResolvedProviderZone?.IsTarget);
        Assert.True(session.TryGetCurrentLocalizeValue(entry, out var text));
        Assert.Equal("map", text);
        Assert.False(PoolInitialized(request));

        string saved = Path("map.ff");
        File.WriteAllBytes(saved, AssetPackageFixture.FastFile(request));
        Assert.True(PoolInitialized(request));
        Assert.Same(request.Assets, session.LinkRequest.Assets);
        using var reopened = service.Open(new(saved, Isolated.Instance));
        Assert.Equal("map", reopened.GetSingleTargetAsset<LocalizeAsset>()?.Value);
    }

    [Fact]
    public void Unchanged_save_preserves_the_packed_map_without_initializing_the_linker()
    {
        WriteMapWithSharedPreloadTitle();
        string source = Path("mp_dependency.ff");
        using var workspace = new FastFileDocumentService().OpenWithDefaultProfile(source);
        using var session = new FastFileEditingSession(workspace);
        string destination = Path("mp_saved.ff");
        var result = new TransactionalSaveAsService().SaveAs(session, new(destination, false));

        Assert.True(result.Succeeded, string.Join(Environment.NewLine, result.Diagnostics));
        Assert.False(session.IsDirty);
        Assert.False(PoolInitialized(workspace.InitialLinkRequest));
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(destination));
    }

    [Fact]
    public void Replaced_source_cannot_change_an_unchanged_save()
    {
        WriteZone("source.ff", [Localize("title", "original")]);
        var service = new FastFileDocumentService();
        using var workspace = service.Open(new(Path("source.ff"), Isolated.Instance));
        using var session = new FastFileEditingSession(workspace);
        WriteZone("source.ff", [Localize("title", "replaced")]);
        var result = new TransactionalSaveAsService().SaveAs(session, new(Path("saved.ff"), false));
        Assert.True(result.Succeeded, string.Join(Environment.NewLine, result.Diagnostics));
        using var saved = service.Open(new(Path("saved.ff"), Isolated.Instance));
        Assert.Equal("original", saved.GetSingleTargetAsset<LocalizeAsset>()?.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Fresh_validation_streams_the_candidate_and_still_checks_its_final_frame(bool dependencies)
    {
        WriteRequiredZones();
        WriteZone("common_mp.ff", []);
        var content = new byte[150_001];
        new Random(43).NextBytes(content.AsSpan(0, content.Length - 1));
        string name = dependencies ? "mp_dependency" : "isolated.copy";
        WriteZone(name + ".ff", [new RawFileAsset { Name = "large.bin", Len = content.Length - 1, Buffer = content }]);
        string path = Path(name + ".ff");
        LoadedXZone Load(DbLoadSession loader) => dependencies
            ? DbDefaultZoneDependencyLoader.LoadDefaultMpCandidateForValidation(loader, name, path,
                _directory.FullName, [])
            : DbDefaultZoneDependencyLoader.LoadIsolatedCandidateForValidation(loader, path);
        using (var loader = new DbLoadSession())
        {
            var zone = Load(loader);
            Assert.Equal(name, zone.Zone.Name);
            Assert.Null(zone.Observation);
            Assert.True(zone.DecodedZone.IsEmpty);
            var asset = Assert.IsType<RawFileAsset>(Assert.Single(zone.LoadedAssets).Asset);
            var bytes = asset.CaptureBuffer().GetValueOrDefault();
            Assert.False(MemoryMarshal.TryGetArray(bytes, out _));
            Assert.Equal(content, bytes.ToArray());
        }

        byte[] packed = File.ReadAllBytes(path);
        File.WriteAllBytes(path, packed[..^1024]);
        using var invalid = new DbLoadSession();
        Assert.Throws<InvalidDataException>(() => Load(invalid));
    }

    [Fact]
    public void Retired_preload_target_keeps_its_own_link_input_when_the_map_loads()
    {
        WriteMapWithSharedPreloadTitle();
        var service = new FastFileDocumentService();
        using var workspace = service.OpenWithDefaultProfile(Path("mp_dependency_load.ff"));
        Assert.True(workspace.LoadedZone.Zone.Memory.IsReleased);
        Assert.True(PoolInitialized(workspace.InitialLinkRequest));
        string saved = Path("preload.ff");
        File.WriteAllBytes(saved, AssetPackageFixture.FastFile(workspace.InitialLinkRequest));
        using var reopened = service.Open(new(saved, Isolated.Instance));
        Assert.Equal("preload", reopened.GetSingleTargetAsset<LocalizeAsset>()?.Value);
    }

    [Fact]
    public void Committed_ui_retirement_releases_both_history_views_before_the_map_is_published()
    {
        WriteMapWithSharedPreloadTitle();
        WriteZone("ui_mp.ff", [Localize("ui/title", "menu")]);
        var plan = new DefaultMpZoneLoadPlanner(new DbZoneCatalog(_directory.FullName))
            .Build(Path("mp_dependency.ff"), DbZonePlanScope.StableRuntime);
        using var session = new DbLoadSession();
        LoadedXZone? retired = null;
        var result = DbLoadPlanExecutor.Execute(plan, session, (request, _) =>
        {
            if (!request.IsTarget) return;
            retired = Assert.Single(session.LoadHistory, zone => zone.Zone.Name == "ui_mp");
            Assert.True(retired.Zone.Memory.IsReleased);
            Assert.Empty(retired.LoadedAssets);
            Assert.Single(retired.XAssetList.Assets);
        }, deferDependencyPayloads: true);

        Assert.Same(retired, Assert.Single(result.LoadedZones, zone => zone.Zone.Name == "ui_mp"));
        var preload = Assert.Single(result.LoadedZones, zone => zone.Zone.Name == "mp_dependency_load");
        Assert.True(preload.Zone.Memory.IsReleased);
        Assert.Single(preload.LoadedAssets);
    }

    [Fact]
    public void Only_retired_ui_dependencies_release_parsed_rows_and_keep_their_zone_metadata()
    {
        WriteRequiredZones();
        WriteZone("ui_mp.ff", [Localize("ui/title", "menu")]);
        WriteZone("common_mp.ff", []);
        WriteZone("mp_dependency.ff", [Localize("target/title", "map")]);

        var service = new FastFileDocumentService();
        using (var startup = service.OpenWithDefaultProfile(Path("common_mp.ff")))
        {
            var active = Assert.Single(startup.ActiveZones, zone => zone.LogicalZoneName == "ui_mp");
            Assert.Equal("menu", Assert.IsType<LocalizeAsset>(Assert.Single(active.LoadResult.LoadedAssets).Asset).Value);
        }
        using var workspace = service.OpenWithDefaultProfile(Path("mp_dependency.ff"));
        var ui = Assert.Single(workspace.LoadedZones, zone => zone.LogicalZoneName == "ui_mp");
        Assert.False(ui.IsActive);
        Assert.True(ui.LoadResult.Zone.Memory.IsReleased);
        Assert.Empty(ui.LoadResult.LoadedAssets);
        Assert.Equal(XAssetType.Localize, Assert.Single(ui.LoadResult.XAssetList.Assets).Type);
        Assert.DoesNotContain(workspace.AssetCatalog.Entries, entry => entry.NormalizedName == "ui/title");
        Assert.Equal("map", workspace.GetSingleTargetAsset<LocalizeAsset>()?.Value);
    }

    private static bool PoolInitialized(ZoneLinkRequest request) =>
        Assert.IsType<Lazy<LinkAssetPool>>(typeof(ZoneLinkRequest)
            .GetField("pool", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(request)).IsValueCreated;

    [Fact]
    public void Target_runtime_writes_detach_from_the_captured_payload_and_preserve_neighboring_bytes()
    {
        var bytes = new byte[8193];
        new Random(63).NextBytes(bytes.AsSpan(0, bytes.Length - 1));
        WriteZone("target.ff", [
            new RawFileAsset { Name = "large.bin", Len = bytes.Length - 1, Buffer = bytes },
            Localize("after", "still present")]);
        using var workspace = new FastFileDocumentService().Open(new(Path("target.ff"), Isolated.Instance));
        var zone = workspace.LoadedZone;
        var observation = Assert.IsType<ZoneObjectObservation>(zone.Observation);
        var range = Assert.Single(observation.Events.OfType<ZoneMaterialized>(),
            item => item.Length == bytes.Length && item.Destination.BlockType == XFileBlockType.LARGE);
        var tape = observation.DecodedTape.Slice(Assert.IsType<int>(range.DecodedOffset), range.Length);
        var raw = Assert.IsType<RawFileAsset>(zone.LoadedAssets[0].Asset);
        Assert.Equal(tape, raw.CaptureBuffer().GetValueOrDefault());
        var blocks = zone.Context.Blocks;
        var boundary = range.Destination.Add(-1);
        byte[] original = blocks.ReadBytes(boundary, bytes.Length + 2);
        Assert.Equal(bytes, original[1..^1]);
        Assert.Equal(0, original[0]);

        original[2] ^= 0xff;
        blocks.WriteBytes(range.Destination.Add(1), original.AsSpan(2, 1));
        Assert.Equal(original, blocks.ReadBytes(boundary, original.Length));
        Assert.Equal(bytes, tape.ToArray());
        Assert.Equal(bytes, raw.CaptureBuffer().GetValueOrDefault().ToArray());
    }

    [Fact]
    public void Reused_temp_pointer_cells_resolve_only_within_their_own_provider()
    {
        WriteZone("target.ff", [
            new RawFileAsset { Name = "first", Len = 1023, Buffer = new byte[1024] },
            new RawFileAsset { Name = "second", Len = 4095, Buffer = new byte[4096] },
            new RawFileAsset { Name = "third", Len = 2047, Buffer = new byte[2048] },
            Localize("unrelated", "entry")]);
        using var workspace = new FastFileDocumentService().Open(new(Path("target.ff"), Isolated.Instance));
        var zone = workspace.LoadedZone;
        var resolver = ZoneObjectObservationTranslator.Translate(Assert.IsType<ZoneObjectObservation>(zone.Observation));
        var files = zone.LoadedAssets.Select(row => row.Asset).OfType<RawFileAsset>().ToArray();
        Assert.Equal(3, files.Length);
        var pointer = Assert.Single(files.Select(file => file.BufferPointer.Untyped).Distinct());
        Assert.Equal(XFileBlockType.TEMP, pointer.CellAddress?.BlockType);
        foreach (var file in files)
        {
            var match = resolver.ResolvePointer(file, pointer, "RawFile.buffer");
            Assert.Same(resolver.ResolveProviderRootPointer(file, 12, "RawFile.buffer"), match);
            var segment = Assert.Single(resolver.ResolveDirectStorageRange(match, file.BufferLength, "RawFile.buffer"));
            Assert.Equal(file.BufferLength, segment.Symbol.Allocation.Length);
        }
        var other = Assert.IsType<LocalizeAsset>(zone.LoadedAssets[^1].Asset);
        Assert.Throws<InvalidDataException>(() => resolver.ResolvePointer(other, pointer, "unrelated"));
    }

    [Fact]
    public void Dependency_buffers_are_deferred_across_frames_and_stay_bound_to_the_open_file()
    {
        WriteRequiredZones();
        byte[] content = new byte[150_001];
        new Random(42).NextBytes(content.AsSpan(0, 80_000));
        var raw = new RawFileAsset { Name = "large.bin", Len = content.Length - 1, Buffer = content };
        WriteZone("common_mp.ff", [
            raw, Localize("after/payload", "still present"),
            new RawFileAsset { Name = "unopened.bin", Len = 4095, Buffer = new byte[4096] }]);
        WriteZone("mp_dependency.ff", [raw]);
        WriteZone("mp_dependency_load.ff", [
            new RawFileAsset { Name = "preload.bin", Len = content.Length - 1, Buffer = content }]);

        ReadOnlyMemory<byte> unopened;
        using (var workspace = new FastFileDocumentService().Open(
            new(Path("mp_dependency.ff"), new ZonePlan("default_mp"))))
        {
            var zone = Assert.Single(workspace.ActiveZones, item => item.LogicalZoneName == "common_mp").LoadResult;
            Assert.True(zone.DecodedZone.IsEmpty);
            var files = zone.LoadedAssets.Select(row => row.Asset).OfType<RawFileAsset>();
            var large = Assert.Single(files, asset => asset.Name == "large.bin");
            var buffer = large.CaptureBuffer().GetValueOrDefault();
            unopened = Assert.Single(files, asset => asset.Name == "unopened.bin").CaptureBuffer().GetValueOrDefault();
            Assert.Equal(content.Length, buffer.Length);
            Assert.Equal(4096, unopened.Length);
            Assert.False(MemoryMarshal.TryGetArray(buffer, out _));
            Assert.Same(large, workspace.GetSingleTargetAsset<RawFileAsset>());
            var own = Assert.IsType<RawFileAsset>(Assert.Single(workspace.LoadedZone.LoadedAssets)
                .Materialization.RootProvider?.Asset);
            Assert.True(MemoryMarshal.TryGetArray(own.CaptureBuffer().GetValueOrDefault(), out _));
            Assert.Contains(workspace.AssetCatalog.DependencyEntries, entry => entry.NormalizedName == "after/payload");
            var retired = Assert.Single(workspace.LoadedZones, item => item.LogicalZoneName == "mp_dependency_load");
            Assert.False(retired.IsActive);
            Assert.True(retired.LoadResult.Zone.Memory.IsReleased);
            Assert.Equal(content, Assert.IsType<RawFileAsset>(Assert.Single(retired.LoadResult.LoadedAssets).Asset)
                .CaptureBuffer().GetValueOrDefault().ToArray());
            Assert.DoesNotContain(workspace.AssetCatalog.Entries, entry => entry.NormalizedName == "preload.bin");
            File.Move(Path("common_mp.ff"), Path("original.ff"));
            WriteZone("common_mp.ff", []);
            var header = Assert.Single(zone.Context.AssetPool.Slots, slot => slot.Name == "large.bin")
                .ActiveProvider.HeaderBytes;
            var address = XPointerCodec.Decode(BinaryPrimitives.ReadInt32BigEndian(header.Span[12..]));
            Assert.Equal(content[65_530..65_550], zone.Context.Blocks.ReadBytes(address.Add(65_530), 20));
            Assert.Equal(content[^8..], zone.Context.Blocks.ReadBytes(address.Add(content.Length - 8), 16)[..8]);
            Assert.Equal(content, buffer.ToArray());
            Assert.Equal(content[..^1], new RawFileDraft(large).GetLogicalContentCopy());
            var writable = Assert.IsType<byte[]>(large.Buffer);
            writable[0] ^= 1;
            Assert.Equal(content[0], buffer.Span[0]);
        }
        Assert.Throws<ObjectDisposedException>(() => unopened.ToArray());
    }

    [Fact]
    public void Dependency_scan_reads_script_string_across_packed_frames_before_asset_rows()
    {
        string scriptString = WriteCrossFrameDependency();

        using var workspace = new FastFileDocumentService().Open(
            new(Path("mp_dependency.ff"), new ZonePlan("default_mp")));
        var dependency = Assert.Single(workspace.LoadedZones,
            zone => zone.LogicalZoneName == "common_mp").LoadResult;
        Assert.Equal(scriptString, Assert.Single(dependency.XAssetList.ScriptStrings).Value);
        Assert.Contains(workspace.AssetCatalog.DependencyEntries,
            entry => entry.AssetType == XAssetType.Localize &&
                entry.NormalizedName == "after/frame-boundary" && entry.HasDefinition);
    }

    [Fact]
    public void Dependency_scan_rejects_truncated_packed_frame()
    {
        WriteCrossFrameDependency();
        byte[] fastFile = File.ReadAllBytes(Path("common_mp.ff"));
        var cursor = new FastFileCursor(fastFile);
        new DbHeaderReader().Read(cursor, new DbLoadContext());
        int secondFrame = cursor.Offset + sizeof(ushort) + cursor.PeekUInt16();
        int secondFrameLength = BinaryPrimitives.ReadUInt16BigEndian(fastFile.AsSpan(secondFrame));
        Assert.True(secondFrameLength > 1);
        File.WriteAllBytes(Path("common_mp.ff"), fastFile[..(secondFrame + sizeof(ushort) + secondFrameLength / 2)]);

        Assert.Throws<InvalidDataException>(() => new FastFileDocumentService().Open(
            new(Path("mp_dependency.ff"), new ZonePlan("default_mp"))));
    }

    [Fact]
    public void Dependency_scan_validates_padding_frames_after_the_last_deferred_payload()
    {
        WriteRequiredZones();
        WriteZone("common_mp.ff", [new RawFileAsset { Name = "last.bin", Len = 8191, Buffer = new byte[8192] }]);
        WriteZone("mp_dependency.ff", [Localize("target/title", "target")]);
        var service = new FastFileDocumentService();
        byte[] padded = new byte[2 * 65536 + 1];
        using (var isolated = service.Open(new(Path("common_mp.ff"), Isolated.Instance)))
            isolated.LoadedZone.ZoneBytes.CopyTo(padded);
        padded[^1] = 1;
        var package = new FastFilePackager().PackageGreenfield(padded, 1, 1);
        Assert.True(package.Succeeded, string.Join(Environment.NewLine, package.Errors));
        File.WriteAllBytes(Path("common_mp.ff"), package.Bytes.GetValueOrDefault().ToArray());

        var error = Assert.Throws<InvalidDataException>(() =>
            service.Open(new(Path("mp_dependency.ff"), new ZonePlan("default_mp"))));
        Assert.Contains("non-zero unparsed tail", error.Message);
    }

    [Fact]
    public void Zone_plan_resolves_target_references_and_preserves_dependency_provider_order()
    {
        WriteRequiredZones();
        WriteZone("common_mp.ff", [
            Localize("shared/title", "from common"), Localize("dependency/only", "from dependency"),
            Localize("shared/priority", "common priority")]);
        WriteZone("mp_dependency.ff", [
            Localize(",shared/title", null), Localize("target/title", "from target"),
            Localize("shared/priority", "target priority")]);

        var service = new FastFileDocumentService();
        using var workspace = service.Open(new(Path("mp_dependency.ff"), new ZonePlan("default_mp")));
        Assert.Equal("default_mp", workspace.ZonePlanProfileName);
        Assert.Equal("mp_dependency.ff", System.IO.Path.GetFileName(
            Assert.Single(workspace.LoadedZones, zone => zone.IsTarget).PhysicalPath));
        string[] order = workspace.LoadedZones.Select(zone => zone.LogicalZoneName).ToArray();
        Assert.True(Array.IndexOf(order, "common_mp") < Array.IndexOf(order, "mp_dependency"));

        var reference = Assert.Single(workspace.AssetCatalog.TargetEntries,
            entry => entry.OriginalName == ",shared/title");
        Assert.Equal(WorkspaceAssetOrigin.TargetResolvedReference, reference.Origin);
        Assert.Equal("shared/title", reference.NormalizedName);
        Assert.Equal("common_mp", reference.ResolvedProviderZone?.LogicalZoneName);
        Assert.True(reference.HasDefinition);
        var provider = Assert.Single(workspace.AssetCatalog.DependencyEntries,
            entry => entry.AssetType == XAssetType.Localize && entry.NormalizedName == "dependency/only");
        Assert.Equal("common_mp", provider.ResolvedProviderZone?.LogicalZoneName);
        Assert.True(provider.HasDefinition);
        var overridden = Assert.Single(workspace.AssetCatalog.TargetEntries,
            entry => entry.OriginalName == "shared/priority");
        Assert.Equal("common_mp", overridden.ResolvedProviderZone?.LogicalZoneName);
        Assert.True(overridden.HasDefinition);

        using var session = new FastFileEditingSession(workspace);
        Assert.True(session.TryGetCurrentLocalizeValue(reference, out var referenceValue));
        Assert.Equal("from common", referenceValue);
        Assert.True(session.TryGetCurrentLocalizeValue(provider, out var first));
        Assert.True(session.TryGetCurrentLocalizeValue(provider, out var second));
        Assert.Equal("from dependency", first);
        Assert.Equal(first, second);
        Assert.True(session.TryGetCurrentLocalizeValue(overridden, out var authoredValue));
        Assert.Equal("target priority", authoredValue);

        var own = Assert.Single(session.Document.Rows, entry => entry.OriginalName == "target/title");
        var editor = Assert.IsType<AssetEditorSession>(
            AssetAuthoringAdapterRegistry.CreateDefault().CreateSurface(session, own));
        Assert.True(editor.Apply<LocalizeDraft>(draft => draft.SetValue("edited target")));
        editor.Close();
        string savedPath = Path("mp_dependency_saved.ff");
        var saved = new TransactionalSaveAsService().SaveAs(session, new(savedPath, false));
        Assert.True(saved.Succeeded, string.Join(Environment.NewLine, saved.Diagnostics));
        Assert.False(session.IsDirty);
        string copyPath = Path("mp_copy.ff");
        var copied = new TransactionalSaveAsService().SaveAs(session, new(copyPath, false));
        Assert.True(copied.Succeeded, string.Join(Environment.NewLine, copied.Diagnostics));
        Assert.Equal(File.ReadAllBytes(savedPath), File.ReadAllBytes(copyPath));

        using var reopened = service.Open(new(savedPath, new ZonePlan("default_mp")));
        Assert.Equal("edited target", Assert.IsType<LocalizeAsset>(
            Assert.Single(reopened.LoadedZone.LoadedAssets,
                asset => asset.Asset is LocalizeAsset localize && localize.Name == "target/title").Asset).Value);
        var reopenedReference = Assert.Single(reopened.AssetCatalog.TargetEntries,
            entry => entry.OriginalName == ",shared/title");
        Assert.Equal("common_mp", reopenedReference.ResolvedProviderZone?.LogicalZoneName);
    }

    [Fact]
    public void Dependency_material_export_records_embedded_shader_as_external_requirement()
    {
        WriteRequiredZones();
        BaseAsset[] definitions = MaterialDefinitions();
        File.WriteAllBytes(Path("common_mp.ff"), AssetPackageFixture.FastFile(
            definitions, definitions.Where(asset => asset.SerializedAssetType != XAssetType.PixelShader)));
        WriteZone("mp_dependency.ff", [Localize("target/title", "target")]);

        using var workspace = new FastFileDocumentService().Open(
            new(Path("mp_dependency.ff"), new ZonePlan("default_mp")));
        var material = Assert.Single(workspace.AssetCatalog.DependencyEntries,
            entry => entry.AssetType == XAssetType.Material && entry.NormalizedName == "dependency/material");
        var techset = Assert.Single(workspace.AssetCatalog.DependencyEntries,
            entry => entry.AssetType == XAssetType.Techset && entry.NormalizedName == "dependency/techset");
        Assert.Equal("common_mp", material.ResolvedProviderZone?.LogicalZoneName);
        Assert.True(material.HasDefinition);
        using var session = new FastFileEditingSession(workspace);

        var first = session.PreviewAssetPackageExport([material, techset]);
        Assert.DoesNotContain(first.Rows, row => row.Status == AssetPackageStatus.Blocked);
        Assert.Equal(AssetPackageStatus.Included,
            Assert.Single(first.Rows, row => row.Type == XAssetType.Material).Status);
        Assert.Equal(AssetPackageStatus.Included,
            Assert.Single(first.Rows, row => row.Type == XAssetType.Techset).Status);
        var shader = Assert.Single(first.Rows, row => row.Type == XAssetType.PixelShader);
        Assert.Equal(AssetPackageStatus.Required, shader.Status);
        Assert.Equal("dependency/pixel", shader.Name);
        string packagePath = Path("dependency.iw4pkg");
        first.WriteTo(packagePath);

        using var archive = File.OpenRead(packagePath);
        var package = AssetPackageArchive.Read(archive);
        string exportedPath = Path("exported.ff");
        File.WriteAllBytes(exportedPath, package.FastFile);
        using var exported = new FastFileDocumentService().Open(new(exportedPath, Isolated.Instance));
        Assert.Contains(exported.AssetCatalog.TargetEntries,
            entry => entry.AssetType == XAssetType.Material && entry.NormalizedName == "dependency/material");
        Assert.Contains(exported.AssetCatalog.TargetEntries,
            entry => entry.AssetType == XAssetType.Techset && entry.NormalizedName == "dependency/techset");
    }

    private void WriteRequiredZones()
    {
        WriteZone("code_post_gfx_mp.ff", []);
        WriteZone("ui_mp.ff", []);
    }

    private void WriteMapWithSharedPreloadTitle()
    {
        WriteRequiredZones();
        WriteZone("common_mp.ff", []);
        WriteZone("mp_dependency_load.ff", [Localize("shared/title", "preload")]);
        WriteZone("mp_dependency.ff", [Localize("shared/title", "map")]);
    }

    private string WriteCrossFrameDependency()
    {
        WriteRequiredZones();
        string scriptString = new('s', 65_500);
        var asset = Localize("after/frame-boundary", "dependency value");
        var pool = new LinkAssetPool([new LinkAssetProviderSource(asset)]);
        var root = new LinkRoot("dependency", asset.SerializedAssetType, LinkRootIntent.Owned,
            AssetKey.FromDefinition(asset), asset.SerializedAssetName, null);
        File.WriteAllBytes(Path("common_mp.ff"), AssetPackageFixture.FastFile(
            new ZoneLinkRequest(pool, [root], 1, 1, [scriptString])));
        WriteZone("mp_dependency.ff", [Localize("target/title", "target")]);
        return scriptString;
    }

    private static BaseAsset[] MaterialDefinitions()
    {
        byte[] shaderData = new byte[60];
        BinaryPrimitives.WriteUInt32BigEndian(shaderData.AsSpan(0x14), 0x20);
        BinaryPrimitives.WriteUInt32BigEndian(shaderData.AsSpan(0x18), 4);
        BinaryPrimitives.WriteUInt32BigEndian(shaderData.AsSpan(0x1c), 0x38);
        shaderData[0x38] = 0x67;
        var shader = new MaterialShaderAsset
        {
            Name = "dependency/pixel",
            Kind = MaterialShaderKind.Pixel,
            Data = shaderData,
            DataSize = checked((uint)shaderData.Length),
            LoadDefTail = new byte[MaterialShaderAsset.GetLoadDefTailSize(MaterialShaderKind.Pixel)]
        };
        var technique = new MaterialTechniqueAsset
        {
            Name = "dependency/technique",
            PassCount = 1,
            Passes = [new MaterialPassAsset { PixelShader = shader }]
        };
        var techset = new MaterialTechniqueSetAsset
        {
            Name = "dependency/techset",
            TechniqueSlots = Enumerable.Range(0, (int)MaterialTechniqueType.Count)
                .Select(index => new MaterialTechniqueSlot((MaterialTechniqueType)index, default,
                    index == 0 ? technique : null)).ToArray()
        };
        var material = new MaterialAsset
        {
            Info = new MaterialInfo { Name = "dependency/material" },
            TechniqueSet = techset,
            StateBitsEntries = Enumerable.Repeat(
                new MaterialStateBitsEntry(255), MaterialAsset.TechniqueSlotCount).ToArray()
        };
        return [shader, techset, material];
    }

    private void WriteZone(string filename, IReadOnlyList<BaseAsset> definitions) =>
        File.WriteAllBytes(Path(filename), AssetPackageFixture.FastFile(definitions, definitions));

    private string Path(string filename) => System.IO.Path.Combine(_directory.FullName, filename);

    private static LocalizeAsset Localize(string name, string? value) => new() { Name = name, Value = value };

    public void Dispose() => _directory.Delete(recursive: true);
}
