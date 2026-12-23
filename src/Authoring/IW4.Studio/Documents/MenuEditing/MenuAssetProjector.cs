using IW4.Game.Assets.Menu;

namespace IW4.Studio.Documents.MenuEditing;

/// <summary>
/// Boundary facade between detached linker-native Menu assets and immutable
/// editor snapshots. Native lowering is delegated to the typed compilers.
/// </summary>
internal static class MenuAssetProjector
{
    internal static string? LogicalReferenceName(string? value) => value?.TrimStart(',');

    public static MenuEditorSnapshot Project(
        MenuDefAsset definition,
        MenuDocumentIdentity identity) =>
        MenuSnapshotFactory.Create(definition, identity);

    public static MenuFileEditorSnapshot Project(
        MenuFileAsset definition,
        MenuFileDocumentIdentity identity) =>
        MenuFileSnapshotProjector.Create(definition, identity);

    public static MenuDefAsset Apply(
        MenuDefAsset definition,
        MenuDocumentIdentity identity,
        MenuEdit edit,
        out MenuDocumentIdentity nextIdentity)
    {
        MenuDocumentCompiler.MenuEditResult result =
            MenuDocumentCompiler.Apply(definition, identity, edit);
        nextIdentity = result.Identity;
        return result.Data;
    }

    public static MenuFileAsset Apply(
        MenuFileAsset definition,
        MenuFileDocumentIdentity identity,
        MenuFileEdit edit,
        out MenuFileDocumentIdentity nextIdentity)
    {
        MenuFileEditResultAsset result = MenuFileDocumentCompiler.Apply(
            definition,
            identity,
            edit);
        nextIdentity = result.Identity;
        return result.Definition;
    }

    public static MenuFileAsset Clone(MenuFileAsset definition) => new()
    {
        NamePointer = definition.NamePointer,
        Name = definition.Name,
        MenuCount = definition.MenuCount,
        MenusPointer = definition.MenusPointer,
        Menus = definition.Menus.Select(CloneRegistration).ToArray()
    };

    private static MenuDefAsset? RegistrationDefinition(MenuDefReference reference) =>
        reference.Pointer.ConsumesSource
            ? reference.SourceMenu ?? reference.CanonicalMenu
            : reference.CanonicalMenu;

    internal static MenuDefReference CloneRegistration(MenuDefReference reference)
    {
        MenuDefAsset? source = RegistrationDefinition(reference);
        return new MenuDefReference(
            reference.Index,
            reference.Pointer,
            source is null
                ? null
                : new MenuGraphClone(false).CloneMenu(source));
    }

    public static bool SemanticallyEquals(MenuDefAsset left, MenuDefAsset right) =>
        MenuDefinitionComparison.SameMenu(left, right);

    public static bool SemanticallyEquals(MenuFileAsset left, MenuFileAsset right) =>
        string.Equals(left.Name, right.Name, StringComparison.Ordinal) &&
        left.MenuCount == right.MenuCount &&
        AssetSequenceComparison.SequenceEqual(left.Menus, right.Menus, SameRegistration);

    private static bool SameRegistration(MenuDefReference left, MenuDefReference right) =>
        left.Index == right.Index &&
        left.Pointer == right.Pointer &&
        (RegistrationDefinition(left), RegistrationDefinition(right)) switch
        {
            (null, null) => true,
            (MenuDefAsset first, MenuDefAsset second) => SemanticallyEquals(first, second),
            _ => false
        };

    public static IReadOnlyList<AssetValidationIssue> Validate(
        MenuEditorSnapshot snapshot) => snapshot.ValidationIssues;

    public static IReadOnlyList<AssetValidationIssue> Validate(
        MenuFileEditorSnapshot snapshot) => MenuEditorValidation.Validate(snapshot);
}
