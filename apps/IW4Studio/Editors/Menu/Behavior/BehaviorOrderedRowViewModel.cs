using System.Collections.ObjectModel;
using IW4.Studio.Desktop.ViewModels;

namespace IW4.Studio.Desktop.Editors.Menu.Behavior;

public abstract class BehaviorOrderedRowViewModel : ObservableObject
{
    private bool _canMoveUp;
    private bool _canMoveDown;

    public ViewModelCommand? MoveUpCommand { get; private set; }
    public ViewModelCommand? MoveDownCommand { get; private set; }
    public ViewModelCommand? RemoveCommand { get; private set; }

    // Bind the commands before the collection publishes the row. Moving keeps
    // the same keys and targets, while removing can resolve a duplicate.
    internal static void Insert<T>(
        ObservableCollection<T> rows, T row, Action moved, Action removed, int? index = null)
        where T : BehaviorOrderedRowViewModel
    {
        void Move(int offset)
        {
            int source = rows.IndexOf(row);
            int destination = source + offset;
            if (source < 0 || destination < 0 || destination >= rows.Count)
                return;

            rows.Move(source, destination);
            RefreshOrdering(rows);
            moved();
        }

        void Remove()
        {
            if (!rows.Remove(row))
                return;

            RefreshOrdering(rows);
            removed();
        }

        row.MoveUpCommand = new ViewModelCommand(() => Move(-1), () => row._canMoveUp);
        row.MoveDownCommand = new ViewModelCommand(() => Move(1), () => row._canMoveDown);
        row.RemoveCommand = new ViewModelCommand(Remove);
        rows.Insert(index ?? rows.Count, row);
    }

    internal static void RefreshOrdering(IReadOnlyList<BehaviorOrderedRowViewModel> rows)
    {
        for (int index = 0; index < rows.Count; index++)
            rows[index].SetPosition(index, rows.Count);
    }

    protected virtual void SetPosition(int index, int count)
    {
        bool canMoveUp = index > 0;
        bool canMoveDown = index < count - 1;
        if (_canMoveUp != canMoveUp)
        {
            _canMoveUp = canMoveUp;
            MoveUpCommand?.RaiseCanExecuteChanged();
        }
        if (_canMoveDown != canMoveDown)
        {
            _canMoveDown = canMoveDown;
            MoveDownCommand?.RaiseCanExecuteChanged();
        }
    }
}
