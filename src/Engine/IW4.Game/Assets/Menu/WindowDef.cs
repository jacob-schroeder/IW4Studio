using IW4.Game.Assets.Material;
using IW4.Game.Math;
using IW4.Game.Pointers;

namespace IW4.Game.Assets.Menu;

public sealed class WindowDef
{
    public const int SerializedSize = 176;

    public WindowDef() : this(new(), new()) { }

    internal WindowDef(RectangleDef rect, RectangleDef rectClient)
    {
        Rect = rect;
        RectClient = rectClient;
    }

    public XString NamePointer { get; init; }
    public string? Name { get; set; }
    public RectangleDef Rect { get; init; }
    public RectangleDef RectClient { get; init; }
    public XString GroupPointer { get; init; }
    public string? Group { get; set; }
    public WindowStyle Style { get; init; }
    public WindowBorder Border { get; init; }

    // OwnerDraw selects the paint routine. The observed PS3 and Xbox 360 visibility checks accept every mask.
    public WindowOwnerDraw OwnerDraw { get; init; }
    public int OwnerDrawFlags { get; init; }
    public float BorderSize { get; init; }
    public WindowStaticFlags StaticFlags { get; init; }
    public IReadOnlyList<WindowDynamicFlags> DynamicFlags { get; init; } = [];
    public int NextTime { get; init; }
    public Vec4 ForeColor { get; init; } = new();
    public Vec4 BackColor { get; init; } = new();
    public Vec4 BorderColor { get; init; } = new();
    public Vec4 OutlineColor { get; init; } = new();
    public Vec4 DisableColor { get; init; } = new();
    public XPointer<MaterialAsset> Background { get; init; }
    public MaterialAsset? BackgroundMaterial { get; set; }
    public string? BackgroundMaterialName { get; set; }
}
