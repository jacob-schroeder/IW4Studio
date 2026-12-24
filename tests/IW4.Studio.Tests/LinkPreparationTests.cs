using IW4.Game.Assets.Localize;
using IW4.Linker.Contracts;
using IW4.Studio.Documents;
using Xunit;

namespace IW4.Studio.Tests;

public sealed class LinkPreparationTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("IW4.LinkPreparation.");

    [Fact]
    public async Task Unapplied_no_op_and_quickly_reverted_edits_leave_original_pool_lazy()
    {
        using var session = OpenSession();
        AssetEditorSession editor = OpenEditor(session);
        ZoneLinkRequest original = session.Workspace.InitialLinkRequest;

        editor.OpenDraft<LocalizeDraft>().SetValue("unapplied");
        Assert.False(editor.Apply<LocalizeDraft>(draft => draft.SetValue("original")));
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.False(original.AreAssetsPrepared);

        Assert.True(editor.Apply<LocalizeDraft>(draft => draft.SetValue("changed")));
        Assert.True(editor.Revert());
        Assert.False(session.IsDirty);
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.False(original.AreAssetsPrepared);
    }

    [Fact]
    public void Sustained_applied_edit_prepares_the_pool_used_by_save()
    {
        using var session = OpenSession();
        AssetEditorSession editor = OpenEditor(session);
        ZoneLinkRequest original = session.Workspace.InitialLinkRequest;
        Assert.False(original.AreAssetsPrepared);

        Assert.True(editor.Apply<LocalizeDraft>(draft => draft.SetValue("changed")));
        Assert.True(SpinWait.SpinUntil(
            () => original.AreAssetsPrepared, TimeSpan.FromSeconds(10)));

        LinkAssetProvider originalProvider = Assert.Single(original.Assets.Providers);
        Assert.Contains(session.LinkRequest.Assets.Providers,
            provider => ReferenceEquals(provider, originalProvider));
        string destination = Path.Combine(_directory.FullName, "saved.ff");
        SaveAsResult result = new TransactionalSaveAsService().SaveAs(
            session, new SaveAsRequest(destination, AllowOverwrite: false));
        Assert.True(result.Succeeded, string.Join(Environment.NewLine, result.Diagnostics));
    }

    [Fact]
    public void Immediate_save_and_disposal_cancel_pending_preparation()
    {
        var session = OpenSession();
        AssetEditorSession editor = OpenEditor(session);
        ZoneLinkRequest original = session.Workspace.InitialLinkRequest;
        Assert.True(editor.Apply<LocalizeDraft>(draft => draft.SetValue("changed")));

        string destination = Path.Combine(_directory.FullName, "immediate.ff");
        SaveAsResult result = new TransactionalSaveAsService().SaveAs(
            session, new SaveAsRequest(destination, AllowOverwrite: false));
        Assert.True(result.Succeeded, string.Join(Environment.NewLine, result.Diagnostics));
        Assert.True(original.AreAssetsPrepared);
        Assert.False(session.IsDirty);
        session.Dispose();
        session.Workspace.Dispose();
    }

    private FastFileEditingSession OpenSession()
    {
        var asset = new LocalizeAsset { Name = "test/title", Value = "original" };
        string source = Path.Combine(_directory.FullName, "source.ff");
        File.WriteAllBytes(source, AssetPackageFixture.FastFile([asset], [asset]));
        return new FastFileEditingSession(new FastFileDocumentService().Open(
            new FastFileDocumentOpenRequest(source, Isolated.Instance)));
    }

    private static AssetEditorSession OpenEditor(FastFileEditingSession session) =>
        Assert.IsType<AssetEditorSession>(
            AssetAuthoringAdapterRegistry.CreateDefault().CreateSurface(
                session, Assert.Single(session.Document.Rows)));

    public void Dispose() => _directory.Delete(recursive: true);
}
