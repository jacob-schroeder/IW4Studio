namespace IW4.Studio.Desktop.Editors.Inspector;

public interface IInspectorSingleInputRow : IInspectorStagedPropertyRow
{
    string Label { get; }
    string? Description { get; }
    bool HasInfoIcon { get; }
    string Input { get; set; }
    bool IsReadOnly { get; }
    bool IsInteractionBlocked { get; }
    string? ValidationMessage { get; }
    bool HasValidationError { get; }
}
