using System.Collections.ObjectModel;
using System.Text;
using IW4.Gsc.Syntax;
using IW4.Gsc.Semantics;

namespace IW4.Gsc.BuiltIns;

public enum Iw4GscBuiltInKind
{
    Function,
    Method,
    VmIntrinsic
}

public enum Iw4GscBuiltInReceiver
{
    None,
    Entity,
    Player,
    ScriptEntity,
    HudElement,
    Helicopter,
    Vehicle,
    Object
}

/// <summary>Literal values that the script editor can suggest for an argument.</summary>
public enum Iw4GscArgumentKind
{
    None,
    Weapon,
    Model,
    Menu,
    Sound,
    Material,
    Dvar,
    Tag,
    Fx,
    Animation,
    LocalizedString,
    StringTable,
    ShellShock,
    HeadIcon,
    Map,
    VisionSet
}

internal sealed record BuiltInParameter(
    string Name,
    string Type,
    string Meaning,
    Iw4GscArgumentKind Kind = Iw4GscArgumentKind.None,
    bool Optional = false,
    bool Repeating = false)
{
    internal string Label => Optional ? $"[{Name}]" : Name;
    internal string Help => $"{Name} ({Type}{(Optional ? ", optional" : "")}) - {Meaning}";
}

/// <summary>One callable in native resolver order, with authoring help shared by
/// the editor and the generated reference. Hints do not change call validation.</summary>
public sealed class Iw4GscBuiltInDefinition
{
    private readonly BuiltInParameter[]? _parameters;
    private readonly int _repeatFrom;

    internal Iw4GscBuiltInDefinition(
        string name,
        string nativeHandler,
        Iw4GscBuiltInKind kind,
        Iw4GscBuiltInReceiver receiver,
        bool developerOnly,
        string summary,
        string result,
        BuiltInParameter[]? parameters,
        int lineStart)
    {
        Name = name;
        NativeHandler = nativeHandler;
        Kind = kind;
        Receiver = receiver;
        DeveloperOnly = developerOnly;
        _parameters = parameters;
        _repeatFrom = parameters is null ? -1 : Array.FindIndex(parameters, parameter => parameter.Repeating);

        string prefix = receiver == Iw4GscBuiltInReceiver.None ? "" : $"<{ReceiverLabel}> ";
        string arguments = parameters is null ? "?" :
            string.Join(", ", parameters.Select(parameter => parameter.Label));
        if (_repeatFrom >= 0)
            arguments += ", ...";
        DisplaySignature = kind == Iw4GscBuiltInKind.VmIntrinsic && receiver == Iw4GscBuiltInReceiver.None
            ? (arguments.Length == 0 ? name : $"{name} {arguments}")
            : $"{prefix}{name}({arguments})";
        ReferenceSpan = new GscTextSpan(lineStart + prefix.Length, name.Length);
        Description = summary + (result == "void" ? "" : $"\nReturns {result}") +
            (developerOnly ? "\nDeveloper-only" : "");
    }

    public string Name { get; }
    public string NativeHandler { get; }
    public Iw4GscBuiltInKind Kind { get; }
    public Iw4GscBuiltInReceiver Receiver { get; }
    public bool DeveloperOnly { get; }
    public GscTextSpan ReferenceSpan { get; }
    public string DisplaySignature { get; }
    public string Description { get; }

    public string ReceiverLabel => Receiver switch
    {
        Iw4GscBuiltInReceiver.None => string.Empty,
        Iw4GscBuiltInReceiver.Entity => "entity",
        Iw4GscBuiltInReceiver.Player => "player",
        Iw4GscBuiltInReceiver.ScriptEntity => "script entity",
        Iw4GscBuiltInReceiver.HudElement => "HUD element",
        Iw4GscBuiltInReceiver.Helicopter => "helicopter",
        Iw4GscBuiltInReceiver.Vehicle => "vehicle",
        Iw4GscBuiltInReceiver.Object => "object",
        _ => throw new ArgumentOutOfRangeException()
    };

    public string GetParameterHelp(int zeroBasedIndex) => _parameters switch
    {
        null => "Argument list unconfirmed",
        [] => "No parameters",
        _ => GetParameter(zeroBasedIndex) is { } parameter
            ? $"Argument {zeroBasedIndex + 1} - {parameter.Help}"
            : "No further documented parameters"
    };

    public Iw4GscArgumentKind GetCompletionKind(int zeroBasedIndex) =>
        GetParameter(zeroBasedIndex)?.Kind ?? Iw4GscArgumentKind.None;

    private BuiltInParameter? GetParameter(int index)
    {
        if (_parameters is null || index < 0)
            return null;
        if (index < _parameters.Length)
            return _parameters[index];
        // Some calls repeat a group, e.g. setClientDvars(name, value, ...).
        return _repeatFrom < 0 ? null :
            _parameters[_repeatFrom + (index - _repeatFrom) % (_parameters.Length - _repeatFrom)];
    }
}

/// <summary>
/// Generated, read-only navigation target for the executable-owned language
/// surface. It is kept separate from host-supplied RawFile documents.
/// </summary>
public sealed class Iw4GscBuiltInReferenceDocument
{
    private readonly IReadOnlyList<Iw4GscBuiltInDefinition> _definitions;
    private readonly IReadOnlyDictionary<string, Iw4GscBuiltInDefinition[]> _byName;

    internal Iw4GscBuiltInReferenceDocument(
        string text,
        IEnumerable<Iw4GscBuiltInDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(definitions);
        Text = text;
        Iw4GscBuiltInDefinition[] copiedDefinitions = definitions.ToArray();
        _definitions = Array.AsReadOnly(copiedDefinitions);
        _byName = new ReadOnlyDictionary<string, Iw4GscBuiltInDefinition[]>(
            copiedDefinitions
                .GroupBy(definition => definition.Name, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => group.ToArray(),
                    StringComparer.Ordinal));
    }

    public string Title => "IW4 multiplayer engine built-ins";

    public string Text { get; }

    public IReadOnlyList<Iw4GscBuiltInDefinition> Definitions => _definitions;

    public Iw4GscBuiltInDefinition? FindIntrinsic(string name) =>
        _byName.TryGetValue(name.ToLowerInvariant(), out var definitions)
            ? definitions.FirstOrDefault(entry => entry.Kind == Iw4GscBuiltInKind.VmIntrinsic)
            : null;

    public IReadOnlyList<Iw4GscBuiltInDefinition> FindCallables(string namePrefix)
    {
        ArgumentNullException.ThrowIfNull(namePrefix);
        string canonicalPrefix = namePrefix.ToLowerInvariant();
        return Array.AsReadOnly(_definitions
            .Where(definition =>
                definition.Kind != Iw4GscBuiltInKind.VmIntrinsic &&
                definition.Name.StartsWith(
                    canonicalPrefix,
                    StringComparison.Ordinal))
            .OrderBy(definition => definition.Name, StringComparer.Ordinal)
            .ThenBy(definition => definition.Kind)
            .ThenBy(definition => definition.Receiver)
            .ToArray());
    }

    public IReadOnlyList<Iw4GscBuiltInDefinition> FindCallablesByName(
        string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string canonicalName = name.ToLowerInvariant();
        return _byName.TryGetValue(
                   canonicalName,
                   out Iw4GscBuiltInDefinition[]? definitions)
            ? Array.AsReadOnly(definitions
                .Where(definition =>
                    definition.Kind != Iw4GscBuiltInKind.VmIntrinsic)
                .ToArray())
            : [];
    }
}

/// <summary>
/// Built-in catalog for the PS3 TU1.11 multiplayer compiler. Registrations
/// follow the engine's resolver order; correlated Xbox symbols name handlers.
/// </summary>
public static partial class Iw4GscBuiltInCatalog
{
    static Iw4GscBuiltInCatalog() =>
        Multiplayer = BuildMultiplayerDocument();

    public static Iw4GscBuiltInReferenceDocument Multiplayer { get; }

    internal static Iw4GscBuiltInDefinition? ResolveCall(GscSourceText source, GscSyntaxNode call)
    {
        if (call.Production is not (GscProduction.CallExpression or GscProduction.MethodCallExpression)) return null;
        GscSyntaxNode? kind = call.Children.OfType<GscSyntaxNode>()
            .FirstOrDefault(child => child.Production == GscProduction.CallKindDirect);
        GscSyntaxNode? callable = kind?.Children.OfType<GscSyntaxNode>()
            .FirstOrDefault(child => child.Production == GscProduction.CallableNamedFunction);
        if (callable is null) return null;
        GscSyntaxNode named = GscSemanticSyntax.Node(callable.Children[0]);
        if (named.Production != GscProduction.NamedFunctionLocal) return null;
        Iw4GscBuiltInKind expected = call.Production == GscProduction.MethodCallExpression
            ? Iw4GscBuiltInKind.Method : Iw4GscBuiltInKind.Function;
        return Multiplayer.FindCallablesByName(source.GetText(named.Span)).FirstOrDefault(definition => definition.Kind == expected);
    }

    private static Iw4GscBuiltInReferenceDocument BuildMultiplayerDocument()
    {
        var text = new StringBuilder(
            "// IW4 multiplayer engine built-ins\n" +
            "// PS3 TU1.11 resolver order and developer flags. Handler labels include correlated Xbox symbols.\n" +
            "// Signatures are reconstructed from PS3 TU1.14 handlers and stock scripts.\n" +
            "// A question mark marks an unknown argument list. Calls without a return line yield no value.\n" +
            "// Brackets mark optional parameters. A trailing ... repeats the preceding value or group.\n" +
            "// These authoring notes are read-only and do not enforce argument types.\n\n");
        var definitions = new List<Iw4GscBuiltInDefinition>();
        foreach (RegistrationGroup group in GetRegistrationGroups())
        {
            text.Append("// ").Append(group.Title).Append(" (")
                .Append(group.Registrations.Count).AppendLine(")");
            foreach (Registration registration in group.Registrations)
            {
                var definition = new Iw4GscBuiltInDefinition(
                    registration.Name,
                    registration.NativeHandler,
                    group.Kind,
                    group.Receiver,
                    registration.DeveloperOnly,
                    registration.Summary,
                    registration.Result,
                    registration.Parameters,
                    text.Length);
                definitions.Add(definition);
                text.AppendLine(definition.DisplaySignature);
                foreach (string line in definition.Description.Split('\n'))
                    text.Append("    // ").AppendLine(line);
                foreach (BuiltInParameter parameter in registration.Parameters ?? [])
                    text.Append("    // ").AppendLine(parameter.Help);
                if (registration.Example is not null)
                    text.Append("    // Example - ").AppendLine(registration.Example);
                text.Append("    // Handler - ").AppendLine(registration.NativeHandler).AppendLine();
            }
        }

        return new Iw4GscBuiltInReferenceDocument(text.ToString(), definitions);
    }

    private static partial IReadOnlyList<RegistrationGroup>
        GetRegistrationGroups();

    private sealed record Registration(
        string Name,
        string NativeHandler,
        bool DeveloperOnly,
        string Summary,
        string Result,
        params BuiltInParameter[]? Parameters)
    {
        internal string? Example { get; init; }
    }

    private sealed record RegistrationGroup(
        string Title,
        Iw4GscBuiltInKind Kind,
        Iw4GscBuiltInReceiver Receiver,
        IReadOnlyList<Registration> Registrations);
}
