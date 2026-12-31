using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit.Editing;
using CommunityToolkit.Mvvm.Input;
using IW4.Studio.Desktop.Editors.Menu;
using IW4.Studio.Desktop.Themes;

namespace IW4.Studio.Desktop.Views;

/// <summary>
/// Defines the application commands once, then projects them into native and
/// in-window menu surfaces.
/// </summary>
internal static class StudioMenu
{
    private static readonly MenuEntry AboutEntry = new("About IW4 Studio", StudioMenuAction.ShowAbout);
    private static readonly MenuEntry ApplicationEntry = new("IW4 Studio", Items: [AboutEntry]);
    private static readonly MenuEntry MapConverterEntry = new("Map Converter", StudioMenuAction.ShowMapConverter);

    private static readonly MenuEntry OptionsEntry = new(
        "Options",
        Items:
        [
            new("Theme", Items:
            [
                new("Dark Green", Theme: ThemeMode.Dark),
                new("Light Green", Theme: ThemeMode.Light),
                new("Dark Yellow", Theme: ThemeMode.DarkYellow),
                new("Light Yellow", Theme: ThemeMode.LightYellow)
            ])
        ]);

    private static readonly MenuEntry[] Entries =
    [
        new(
            "File",
            Items:
            [
                new("Save As…", StudioMenuAction.SaveAs),
                new("Save As with Fast Compression…", StudioMenuAction.SaveAsFast),
                new("Open another fastfile…", StudioMenuAction.OpenAnother),
                MenuEntry.Separator,
                new("Exit", StudioMenuAction.Exit)
            ]),
        new(
            "Edit",
            Items:
            [
                new("Copy", Clipboard: ApplicationClipboardAction.Copy),
                new("Paste", Clipboard: ApplicationClipboardAction.Paste)
            ]),
        new(
            "Tools",
            Items:
            [
                MapConverterEntry,
                new(
                    "Live Preview",
                    StudioMenuAction.LivePreview,
                    IsVisibleBinding: "LivePreview.CanLaunch"),
                new("Clear Render Cache", StudioMenuAction.ClearRenderCache),
                new("Memory Budget", StudioMenuAction.MemoryBudget),
                new("Extract Loaded Zone…", StudioMenuAction.ExtractZone),
                new(
                    "Dump Applied Source Assets…",
                    StudioMenuAction.DumpSourceAssets,
                    "CanDumpSourceAssets")
            ]),
        OptionsEntry
    ];

    private static readonly MenuEntry WelcomeToolsEntry = new("Tools", Items: [MapConverterEntry]);
    private static readonly MenuEntry[] WelcomeEntries = [WelcomeToolsEntry, OptionsEntry];
    private static readonly MenuEntry[] WelcomeWindowEntries =
    [
        ApplicationEntry with { Items = [AboutEntry, MenuEntry.Separator, OptionsEntry] },
        WelcomeToolsEntry
    ];

    public static NativeMenu CreateApplicationMenu(Action showAbout)
    {
        var about = new NativeMenuItem { Header = AboutEntry.Header };
        about.Click += (_, _) => showAbout();
        var menu = new NativeMenu();
        menu.Items.Add(about);
        return menu;
    }

    public static void Install(Window owner, Menu windowMenu, Action<MenuEntry> execute)
    {
        bool welcome = owner is WelcomeWindow;
        var nativeMenu = new NativeMenu();
        foreach (MenuEntry entry in welcome ? WelcomeEntries : Entries)
            nativeMenu.Items.Add(CreateNativeItem(entry, owner, execute));
        NativeMenu.SetMenu(owner, nativeMenu);

        if (!welcome)
            windowMenu.Items.Add(CreateWindowItem(ApplicationEntry, owner, execute));
        foreach (MenuEntry entry in welcome ? WelcomeWindowEntries : Entries)
            windowMenu.Items.Add(CreateWindowItem(entry, owner, execute));
        windowMenu.IsVisible = !OperatingSystem.IsMacOS();
    }

    private static NativeMenuItemBase CreateNativeItem(
        MenuEntry entry,
        Window owner,
        Action<MenuEntry> execute)
    {
        if (entry.IsSeparator)
            return new NativeMenuItemSeparator();

        var item = new NativeMenuItem
        {
            Header = entry.Header,
            Command = entry.CommandFor(owner),
            ToggleType = entry.ToggleType,
            CommandParameter = entry.CommandParameter
        };
        entry.BindState(item, owner, NativeMenuItem.IsEnabledProperty, NativeMenuItem.IsVisibleProperty);
        if (entry.HasClickAction)
            item.Click += (_, _) => execute(entry);
        if (entry.Items is { } children)
        {
            var childMenu = new NativeMenu();
            foreach (MenuEntry child in children)
                childMenu.Items.Add(CreateNativeItem(child, owner, execute));
            if (owner is EditorWindow editor && entry.HasClipboardItems)
                childMenu.NeedsUpdate += (_, _) => editor.ClipboardCommands.Refresh();
            item.Menu = childMenu;
        }

        return item;
    }

    private static Control CreateWindowItem(
        MenuEntry entry,
        Window owner,
        Action<MenuEntry> execute)
    {
        if (entry.IsSeparator)
            return new Separator();

        var item = new MenuItem
        {
            Header = entry.Header,
            Command = entry.CommandFor(owner),
            ToggleType = entry.ToggleType,
            CommandParameter = entry.CommandParameter
        };
        entry.BindState(item, owner, MenuItem.IsEnabledProperty, MenuItem.IsVisibleProperty);
        if (entry.HasClickAction)
            item.Click += (_, _) => execute(entry);
        if (entry.Items is { } children)
        {
            foreach (MenuEntry child in children)
                item.Items.Add(CreateWindowItem(child, owner, execute));
            if (owner is EditorWindow editor && entry.HasClipboardItems)
                item.SubmenuOpened += (_, _) => editor.ClipboardCommands.Refresh();
        }

        return item;
    }

    internal sealed record MenuEntry(
        string? Header = null,
        StudioMenuAction? Action = null,
        string? IsEnabledBinding = null,
        string? IsVisibleBinding = null,
        ThemeMode? Theme = null,
        IReadOnlyList<MenuEntry>? Items = null,
        ApplicationClipboardAction? Clipboard = null,
        bool IsSeparator = false)
    {
        public static MenuEntry Separator { get; } = new(IsSeparator: true);

        internal MenuItemToggleType ToggleType => Theme is null ? MenuItemToggleType.None : MenuItemToggleType.Radio;
        internal string? CommandParameter => Theme?.ToString();
        internal bool HasClickAction => Action is not null || Theme is not null;
        internal bool HasClipboardItems => Items?.Any(child => child.Clipboard is not null) == true;

        internal RelayCommand? CommandFor(Window owner) => (owner as EditorWindow)?.ClipboardCommands.For(Clipboard);

        internal void BindState(AvaloniaObject item, Window owner, AvaloniaProperty enabled, AvaloniaProperty visible)
        {
            Binding FromOwner(string property) => new($"DataContext.{property}") { Source = owner };

            if (IsEnabledBinding is not null)
                item.Bind(enabled, FromOwner(IsEnabledBinding));
            if (IsVisibleBinding is not null)
                item.Bind(visible, FromOwner(IsVisibleBinding));
        }

        internal void ExecuteShared(Window owner, Action? showAbout, Action<ThemeMode>? selectTheme)
        {
            if (Theme is { } theme)
                selectTheme?.Invoke(theme);
            else if (Action == StudioMenuAction.ShowAbout)
                showAbout?.Invoke();
            else if (Action == StudioMenuAction.ShowMapConverter)
                _ = new MapConverterWindow().ShowDialog(owner);
        }
    }
}

internal enum ApplicationClipboardAction { Copy, Paste }

internal sealed class EditorClipboardCommands
{
    private readonly Window _owner;
    private readonly RelayCommand _copy;
    private readonly RelayCommand _paste;
    private Control? _target;

    public EditorClipboardCommands(Window owner)
    {
        _owner = owner;
        _copy = new RelayCommand(() => CopyOrPaste(true), () => CanCopyOrPaste(true));
        _paste = new RelayCommand(() => CopyOrPaste(false), () => CanCopyOrPaste(false));
        owner.AddHandler(InputElement.GotFocusEvent, (_, e) => RememberFocus(e.NewFocusedElement),
            RoutingStrategies.Bubble, handledEventsToo: true);
    }

    public RelayCommand? For(ApplicationClipboardAction? action) => action switch
    {
        ApplicationClipboardAction.Copy => _copy,
        ApplicationClipboardAction.Paste => _paste,
        _ => null
    };

    public void Refresh()
    {
        RememberFocus(_owner.FocusManager?.GetFocusedElement());
        _copy.NotifyCanExecuteChanged();
        _paste.NotifyCanExecuteChanged();
    }

    private void RememberFocus(IInputElement? element)
    {
        if (element is not Control control || control.FindAncestorOfType<MenuBase>(includeSelf: true) is not null ||
            control.FindAncestorOfType<MenuItem>(includeSelf: true) is not null)
            return;

        _target = control.FindAncestorOfType<TextBox>(includeSelf: true) as Control
            ?? control.FindAncestorOfType<TextArea>(includeSelf: true) as Control
            ?? control.FindAncestorOfType<SelectableTextBlock>(includeSelf: true) as Control
            ?? MenuDesignerView.ClipboardTarget(control);
    }

    private bool CanCopyOrPaste(bool copy) =>
        _target is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true } target &&
        TopLevel.GetTopLevel(target) == _owner && (target switch
        {
            TextBox box => copy ? box.CanCopy : box.CanPaste,
            TextArea area => (copy ? AvaloniaEdit.ApplicationCommands.Copy : AvaloniaEdit.ApplicationCommands.Paste).CanExecute(null, area),
            SelectableTextBlock label => copy && label.CanCopy,
            MenuDesignerView designer => designer.ClipboardCommand(copy)?.CanExecute(null) == true,
            _ => false
        });

    private void CopyOrPaste(bool copy)
    {
        if (!CanCopyOrPaste(copy))
            return;
        switch (_target)
        {
            case TextBox box:
                if (copy) box.Copy();
                else box.Paste();
                break;
            case TextArea area:
                (copy ? AvaloniaEdit.ApplicationCommands.Copy : AvaloniaEdit.ApplicationCommands.Paste).Execute(null, area);
                break;
            case SelectableTextBlock label:
                label.Copy();
                break;
            case MenuDesignerView designer:
                designer.ClipboardCommand(copy)?.Execute(null);
                break;
        }
    }
}

internal enum StudioMenuAction
{
    ShowAbout,
    ShowMapConverter,
    SaveAs,
    SaveAsFast,
    MemoryBudget,
    ExtractZone,
    DumpSourceAssets,
    OpenAnother,
    Exit,
    LivePreview,
    ClearRenderCache
}
