using Avalonia.Controls;
using Avalonia.Input;

namespace IW4.Studio.Desktop.Editors.Inspector;

internal static class InspectorStagedInput
{
    internal static void Commit(object? sender)
    {
        if (sender is Control { DataContext: IInspectorStagedPropertyRow row })
            row.CommitInput();
    }

    internal static void HandleKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not Control { DataContext: IInspectorStagedPropertyRow row })
            return;

        switch (e.Key)
        {
            case Key.Enter:
                row.CommitInput();
                break;
            case Key.Escape:
                row.ResetInput();
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
