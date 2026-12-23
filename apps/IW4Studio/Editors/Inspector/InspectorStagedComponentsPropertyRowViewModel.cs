using System.Runtime.CompilerServices;

namespace IW4.Studio.Desktop.Editors.Inspector;

public abstract class InspectorStagedComponentsPropertyRowViewModel<TValue>
    : InspectorPropertyRowViewModel, IInspectorStagedPropertyRow
{
    protected InspectorStagedComponentsPropertyRowViewModel(
        string label,
        string fieldPath,
        TValue value,
        string? description,
        bool isReadOnly)
        : base(label, fieldPath, description, isReadOnly)
    {
        AppliedValue = value;
    }

    protected TValue AppliedValue { get; set; }

    public bool HasStagedValue => !EqualsInput(AppliedValue);

    public bool CanCommit => IsEditable && HasStagedValue && !HasValidationError;

    public abstract bool CommitInput();

    public void ResetInput()
    {
        SetInputs(AppliedValue);
        ValidateInput();
        NotifyInputStateChanged();
    }

    protected void SetComponentInput(
        ref string field,
        string? value,
        [CallerMemberName] string? propertyName = null)
    {
        value ??= string.Empty;
        if (!SetProperty(ref field, value, propertyName))
            return;

        ValidateInput();
        NotifyInputStateChanged();
    }

    protected void NotifyInputStateChanged()
    {
        OnPropertyChanged(nameof(HasStagedValue));
        OnPropertyChanged(nameof(CanCommit));
        OnComponentInputStateChanged();
    }

    protected virtual void OnComponentInputStateChanged()
    {
    }

    protected abstract bool EqualsInput(TValue value);

    protected abstract void SetInputs(TValue value);

    protected abstract void ValidateInput();
}
