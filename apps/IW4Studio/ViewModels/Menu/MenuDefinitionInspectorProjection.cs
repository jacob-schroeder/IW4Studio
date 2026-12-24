using System.Globalization;
using IW4.Game.Assets.Menu;
using IW4.Game.Zone;
using IW4.Studio.Desktop.Editors.Inspector;
using IW4.Studio.Documents.MenuEditing;
using IW4.Studio.Documents.MenuEditing.Behavior;

namespace IW4.Studio.Desktop.ViewModels.Menu;

internal static partial class MenuInspectorProjection
{
    private static InspectorSelectionViewModel Menu(
        MenuDesignerViewModel designer,
        MenuEditorSnapshot snapshot)
    {
        MenuSettingsValue settings = snapshot.Settings;
        Action<Func<MenuSettingsValue, MenuSettingsValue>>? update =
            designer.IsEditable ? designer.UpdateSettings : null;

        return new InspectorSelectionViewModel(
            MenuPresentationText.MenuTitle(snapshot.Name),
            "MENU",
            [
                new InspectorSectionViewModel(
                    "IDENTITY",
                    [
                        ReadOnly(
                            "Name",
                            "menu.window.name",
                            snapshot.Name,
                            "This name identifies the menu and is read-only."),
                        ReadOnly(
                            "Items",
                            "menu.items",
                            snapshot.Items.Count.ToString("N0")),
                        ReadOnly(
                            "Complete",
                            "menu.complete",
                            Bool(snapshot.IsComplete))
                    ]),
                new InspectorSectionViewModel(
                    "GENERAL",
                    [
                        Text(
                            "Font",
                            "menu.font",
                            settings.Font,
                            Adapt(update, (MenuSettingsValue current, string value) =>
                                current with { Font = EmptyToNull(value) }),
                            "Name of the menu's font set."),
                        new InspectorBooleanPropertyRowViewModel(
                            "Fullscreen",
                            "menu.fullscreen",
                            settings.Fullscreen != 0,
                            Adapt(update, (MenuSettingsValue current, bool value) =>
                                current with { Fullscreen = value ? 1 : 0 })),
                        new InspectorIntegerPropertyRowViewModel(
                            "Font index",
                            "menu.fontIndex",
                            settings.FontIndex,
                            Adapt(update, (MenuSettingsValue current, int value) =>
                                current with { FontIndex = value })),
                        IntegerChoice(
                            "Material track",
                            "menu.imageTrack",
                            settings.ImageTrack,
                            ImageTrackChoices,
                            Adapt(update, (MenuSettingsValue current, int value) =>
                                current with { ImageTrack = value }),
                            "UI menus normally use UI (3) and HUD menus use HUD (7). Changing the track updates every resolved item in this menu."),
                        Text(
                            "Allowed bind",
                            "menu.allowedBinding",
                            settings.AllowedBinding,
                            Adapt(update, (MenuSettingsValue current, string value) =>
                                current with { AllowedBinding = EmptyToNull(value) })),
                        Text(
                            "Sound set",
                            "menu.soundName",
                            settings.SoundName,
                            Adapt(update, (MenuSettingsValue current, string value) =>
                                current with { SoundName = EmptyToNull(value) }),
                            "Enter the name of the sound set.")
                    ]),
                new InspectorSectionViewModel(
                    "TRANSITION AND FOCUS",
                    [
                        new InspectorIntegerPropertyRowViewModel(
                            "Fade cycle",
                            "menu.fadeCycle",
                            settings.FadeCycle,
                            Adapt(update, (MenuSettingsValue current, int value) =>
                                current with { FadeCycle = value })),
                        new InspectorFloatPropertyRowViewModel(
                            "Fade clamp",
                            "menu.fadeClamp",
                            settings.FadeClamp,
                            Adapt(update, (MenuSettingsValue current, float value) =>
                                current with { FadeClamp = value })),
                        new InspectorFloatPropertyRowViewModel(
                            "Fade amount",
                            "menu.fadeAmount",
                            settings.FadeAmount,
                            Adapt(update, (MenuSettingsValue current, float value) =>
                                current with { FadeAmount = value })),
                        new InspectorFloatPropertyRowViewModel(
                            "Fade in",
                            "menu.fadeInAmount",
                            settings.FadeInAmount,
                            Adapt(update, (MenuSettingsValue current, float value) =>
                                current with { FadeInAmount = value })),
                        new InspectorFloatPropertyRowViewModel(
                            "Blur radius",
                            "menu.blurRadius",
                            settings.BlurRadius,
                            Adapt(update, (MenuSettingsValue current, float value) =>
                                current with { BlurRadius = value })),
                        Color(
                            "Focus color",
                            "menu.focusColor",
                            settings.FocusColor,
                            Adapt(update, (MenuSettingsValue current, InspectorColorValue value) =>
                                current with { FocusColor = Color(value) })),
                        ReadOnly(
                            "Scale rows",
                            "menu.scaleTransitions",
                            settings.ScaleTransitions.Count.ToString("N0")),
                        ReadOnly(
                            "Alpha rows",
                            "menu.alphaTransitions",
                            settings.AlphaTransitions.Count.ToString("N0")),
                        ReadOnly(
                            "X rows",
                            "menu.xTransitions",
                            settings.XTransitions.Count.ToString("N0")),
                        ReadOnly(
                            "Y rows",
                            "menu.yTransitions",
                            settings.YTransitions.Count.ToString("N0"))
                    ]),
                Behavior(designer, snapshot)
            ],
            "Select a window or item in the outline to see its properties.");
    }

    private static InspectorSectionViewModel Behavior(
        MenuDesignerViewModel designer,
        MenuEditorSnapshot snapshot)
    {
        MenuBehaviorSummary value = snapshot.Behavior;
        return new InspectorSectionViewModel(
            "BEHAVIOR",
            [
                new InspectorActionPropertyRowViewModel(
                    "Builder",
                    "menu.behavior",
                    BehaviorSummary(snapshot.DefinitionBehavior),
                    designer.IsEditable && !designer.HasStagedInput
                        ? designer.RequestMenuBehaviorEdit
                        : null,
                    "Open the Menu behavior builder",
                    "Open Menu behavior builder",
                    "Edit MenuDef event hooks and key handlers."),
                ReadOnly(
                    "On open",
                    "menu.onOpen",
                    Bool(value.HasOnOpen)),
                ReadOnly(
                    "Close request",
                    "menu.onCloseRequest",
                    Bool(value.HasOnCloseRequest)),
                ReadOnly(
                    "On close",
                    "menu.onClose",
                    Bool(value.HasOnClose)),
                ReadOnly(
                    "On escape",
                    "menu.onEsc",
                    Bool(value.HasOnEscape)),
                ReadOnly(
                    "Key handlers",
                    "menu.execKeys",
                    Bool(value.HasKeyHandlers)),
                ReadOnly(
                    "Visibility",
                    "menu.visibleExpression",
                    Bool(value.HasVisibleExpression)),
                ReadOnly(
                    "Rect expressions",
                    "menu.rectExpressions",
                    Count(
                        value.HasRectXExpression,
                        value.HasRectYExpression,
                        value.HasRectWidthExpression,
                        value.HasRectHeightExpression)),
                ReadOnly(
                    "Expression support",
                    "menu.expressionData",
                    Bool(value.HasExpressionSupportingData))
            ]);
    }

    private static string BehaviorSummary(
        MenuDefinitionBehaviorBindings value)
    {
        int eventSets = new[]
        {
            value.OnOpen,
            value.OnCloseRequest,
            value.OnClose,
            value.OnEscape
        }.Count(binding => binding.Handlers is not null);

        int keys = value.KeyHandlers.Handlers.Length;
        return $"{eventSets} event{(eventSets == 1 ? string.Empty : "s")} - " +
            $"{keys} key{(keys == 1 ? string.Empty : "s")}";
    }
}
