using IW4.Studio.Desktop.ViewModels;

namespace IW4.Studio.Desktop.Workbench.Tools.MemoryBudget;

public sealed class MemoryAssetList : ObservableObject
{
    private IReadOnlyList<MemoryBudgetRow> _assets = [];
    private MemoryAssetColumn _column = MemoryAssetColumn.Total;
    private bool _descending = true;
    private string _filter = "";

    internal MemoryAssetList(IReadOnlyList<MemoryBudgetRow> assets) => SetAssets(assets);

    public string Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value ?? "")) Refresh();
        }
    }

    public IReadOnlyList<MemoryBudgetRow> Rows { get; private set; } = [];
    public bool IsEmpty => Rows.Count == 0;
    public string AssetHeader => Header(MemoryAssetColumn.Asset, "Asset");
    public string TypeHeader => Header(MemoryAssetColumn.Type, "Type");
    public string MainHeader => Header(MemoryAssetColumn.Main, "Main");
    public string RsxHeader => Header(MemoryAssetColumn.Rsx, "RSX");
    public string TotalHeader => Header(MemoryAssetColumn.Total, "Total");

    internal void SetAssets(IReadOnlyList<MemoryBudgetRow> assets)
    {
        _assets = assets;
        Refresh();
    }

    internal void SortBy(MemoryAssetColumn column)
    {
        _descending = _column == column ? !_descending :
            column is MemoryAssetColumn.Main or MemoryAssetColumn.Rsx or MemoryAssetColumn.Total;
        _column = column;
        OnPropertyChanged(nameof(AssetHeader));
        OnPropertyChanged(nameof(TypeHeader));
        OnPropertyChanged(nameof(MainHeader));
        OnPropertyChanged(nameof(RsxHeader));
        OnPropertyChanged(nameof(TotalHeader));
        Refresh();
    }

    private string Header(MemoryAssetColumn column, string title) =>
        _column != column ? title : title + (_descending ? " ↓" : " ↑");

    private void Refresh()
    {
        string query = Filter.Trim();
        IEnumerable<MemoryBudgetRow> matches = _assets;
        if (query.Length > 0)
        {
            matches = matches.Where(row => row.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                row.Detail.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        StringComparer names = StringComparer.OrdinalIgnoreCase;
        IOrderedEnumerable<MemoryBudgetRow> sorted = _column switch
        {
            MemoryAssetColumn.Asset => Order(matches, row => row.Name, names),
            MemoryAssetColumn.Type => Order(matches, row => row.Detail, names),
            MemoryAssetColumn.Main => Order(matches, row => row.Memory.MainBytes),
            MemoryAssetColumn.Rsx => Order(matches, row => row.Memory.LocalBytes),
            MemoryAssetColumn.Total => Order(matches, row => row.TotalBytes),
            _ => throw new InvalidOperationException($"Unknown memory column {_column}.")
        };
        if (_column != MemoryAssetColumn.Asset) sorted = sorted.ThenBy(row => row.Name, names);
        Rows = sorted.ThenBy(row => row.Detail, names).ToArray();
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private IOrderedEnumerable<MemoryBudgetRow> Order<TKey>(IEnumerable<MemoryBudgetRow> rows,
        Func<MemoryBudgetRow, TKey> key, IComparer<TKey>? comparer = null) =>
        _descending ? rows.OrderByDescending(key, comparer) : rows.OrderBy(key, comparer);
}
