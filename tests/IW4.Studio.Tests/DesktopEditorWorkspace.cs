using System.Numerics;
using IW4.Game.Assets.XModel;
using IW4.Game.Codecs.XModel;
using IW4.Game.Zone;
using IW4.Studio.Documents;
using Xunit;

namespace IW4.Studio.Tests;

internal sealed class DesktopEditorWorkspace : IDisposable
{
    private readonly FastFileWorkspace _workspace = new FastFileDocumentService().CreateBlank(1, 1);
    private readonly FastFileEditingSession _editing;
    private readonly AssetAuthoringAdapterRegistry _registry = AssetAuthoringAdapterRegistry.CreateDefault();

    internal DesktopEditorWorkspace() => _editing = new FastFileEditingSession(_workspace);

    internal WorkspaceAssetCatalogEntry Add(XAssetType type, string name) =>
        _registry.AddAsset(_editing, type, name);

    internal AssetEditorSession Open(WorkspaceAssetCatalogEntry entry) =>
        Assert.IsType<AssetEditorSession>(_registry.CreateSurface(_editing, entry));

    internal AssetEditorSession AddAndOpen(XAssetType type, string name) => Open(Add(type, name));

    internal AssetEditorSession AddGeometry()
    {
        byte[] positions = new byte[3 * XSurfaceVertexCodec.StreamStride];
        byte[] attributes = new byte[positions.Length];
        Vector3[] vertices = [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)];
        for (int i = 0; i < vertices.Length; i++)
            XSurfaceVertexCodec.WriteVertex(positions, attributes, i, vertices[i],
                Vector2.Zero, Vector4.One, Vector3.UnitZ, Vector3.UnitX, 1);

        var surface = new XSurface
        {
            VertCount = 3,
            TriCount = 1,
            TriIndices = [0, 1, 2],
            Verts0 = positions,
            Verts1 = attributes,
            PartBits = new uint[6]
        };
        var asset = new XModelSurfsAsset
        {
            Name = "test/surfaces",
            NumSurfs = 1,
            Surfaces = [surface],
            PartBits = new uint[6]
        };
        WorkspaceAssetCatalogEntry entry = _editing.AddAsset(asset, new XModelSurfsAdapter());
        return Open(entry);
    }

    public void Dispose()
    {
        _editing.Dispose();
        _workspace.Dispose();
    }
}
