using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Game.Math;
using IW4.Game.Assets.Material;

namespace IW4.Game.Assets.Font
{
    public sealed class FontAsset : BaseAsset
    {
        public const int SerializedSize = 24, GlyphSerializedSize = 24;
        public override XAssetType SerializedAssetType => XAssetType.Font;
        public XString NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public int PixelHeight { get; init; }  public int GlyphCount { get; init; }
        public XPointer<MaterialAsset> MaterialPointer { get; init; }  public MaterialAsset? Material { get; init; }
        public XPointer<MaterialAsset> GlowMaterialPointer { get; init; }  public MaterialAsset? GlowMaterial { get; init; }
        public XPointer<FontGlyph[]> GlyphsPointer { get; init; }  public IReadOnlyList<FontGlyph> Glyphs { get; init; } = [];
    }
}

namespace IW4.Game.Assets.Menu
{
    public sealed class RectangleDef
    {
        public const int SerializedSize = 20;
        public float X { get; init; }  public float Y { get; init; }
        public float W { get; init; }  public float H { get; init; }
        public HorizontalAlign HorzAlign { get; init; }
        public VerticalAlign VertAlign { get; init; }
        public ushort Pad12 { get; init; }
    }

    public sealed class WindowDef
    {
        public const int SerializedSize = 176;
        public XString NamePointer { get; init; }  public string? Name { get; set; }
        public RectangleDef Rect { get; init; } = new();  public RectangleDef RectClient { get; init; } = new();
        public XString GroupPointer { get; init; }  public string? Group { get; set; }
        public WindowStyle Style { get; init; }
        public WindowBorder Border { get; init; }
        // OwnerDraw selects the paint routine. The observed PS3 and Xbox 360 visibility checks accept every mask.
        public WindowOwnerDraw OwnerDraw { get; init; }  public int OwnerDrawFlags { get; init; }
        public float BorderSize { get; init; }
        public WindowStaticFlags StaticFlags { get; init; }
        public IReadOnlyList<WindowDynamicFlags> DynamicFlags { get; init; } = [];
        public int NextTime { get; init; }
        public Vec4 ForeColor { get; init; } = new();  public Vec4 BackColor { get; init; } = new();
        public Vec4 BorderColor { get; init; } = new();  public Vec4 OutlineColor { get; init; } = new();
        public Vec4 DisableColor { get; init; } = new();
        public XPointer<MaterialAsset> Background { get; init; }  public MaterialAsset? BackgroundMaterial { get; set; }
        public string? BackgroundMaterialName { get; set; }
    }

    public sealed class MenuTransition
    {
        public const int SerializedSize = 28;
        public MenuTransitionType TransitionType { get; init; }
        public int TargetField { get; init; }  public int StartTime { get; init; }
        public float StartValue { get; init; }  public float EndValue { get; init; }
        public float Time { get; init; }
        public MenuTransitionEndTrigger EndTriggerType { get; init; }
    }

    public sealed class MenuDefAsset : BaseAsset
    {
        public const int SerializedSize = 752;
        public override XAssetType SerializedAssetType => XAssetType.Menu;
        public WindowDef Window { get; init; } = new();
        public override string? SerializedAssetName => Window.Name;
        public XString FontPointer { get; init; }  public string? Font { get; set; }
        public int Fullscreen { get; init; }  public int ItemCount { get; init; }
        public int FontIndex { get; init; }
        public IReadOnlyList<int> CursorItems { get; init; } = [];
        public int FadeCycle { get; init; }
        public float FadeClamp { get; init; }  public float FadeAmount { get; init; }
        public float FadeInAmount { get; init; }  public float BlurRadius { get; init; }
        public XPointer<MenuEventHandlerSet> OnOpen { get; init; }  public MenuEventHandlerSet? OnOpenSet { get; set; }
        public XPointer<MenuEventHandlerSet> OnCloseRequest { get; init; }  public MenuEventHandlerSet? OnCloseRequestSet { get; set; }
        public XPointer<MenuEventHandlerSet> OnClose { get; init; }  public MenuEventHandlerSet? OnCloseSet { get; set; }
        public XPointer<MenuEventHandlerSet> OnEsc { get; init; }  public MenuEventHandlerSet? OnEscSet { get; set; }
        public XPointer<ItemKeyHandler> ExecKeys { get; init; }  public ItemKeyHandler? ExecKeyHandler { get; set; }
        public XPointer<Statement> VisibleExpression { get; init; }  public Statement? VisibleStatement { get; set; }
        public XString AllowedBinding { get; init; }  public string? AllowedBindingString { get; set; }
        public XString SoundName { get; init; }  public string? SoundNameString { get; set; }
        public int ImageTrack { get; init; }
        public Vec4 FocusColor { get; init; } = new();
        public XPointer<Statement> RectXExpression { get; init; }  public Statement? RectXStatement { get; set; }
        public XPointer<Statement> RectYExpression { get; init; }  public Statement? RectYStatement { get; set; }
        public XPointer<Statement> RectWExpression { get; init; }  public Statement? RectWStatement { get; set; }
        public XPointer<Statement> RectHExpression { get; init; }  public Statement? RectHStatement { get; set; }
        public XPointer<XPointer<ItemDefAsset>[]> ItemsPointer { get; init; }
        public IReadOnlyList<MenuTransition> ScaleTransitions { get; init; } = [];
        public IReadOnlyList<MenuTransition> AlphaTransitions { get; init; } = [];
        public IReadOnlyList<MenuTransition> XTransitions { get; init; } = [];
        public IReadOnlyList<MenuTransition> YTransitions { get; init; } = [];
        public XPointer<ExpressionSupportingData> ExpressionData { get; init; }
        public ExpressionSupportingData? ExpressionDataValue { get; set; }
        public IReadOnlyList<ItemDefReference> Items { get; set; } = [];
    }

    public sealed class MenuFileAsset : BaseAsset
    {
        public const int SerializedSize = 12;
        public override XAssetType SerializedAssetType => XAssetType.MenuFile;
        public XString NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public int MenuCount { get; init; }
        public XPointer<XPointer<MenuDefAsset>[]> MenusPointer { get; init; }
        // DB_AddXAsset may resolve a menu reference to an existing canonical entry.
        public IReadOnlyList<MenuDefReference> Menus { get; init; } = [];
    }
}
