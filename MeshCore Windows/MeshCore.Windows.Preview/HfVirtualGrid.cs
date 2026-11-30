namespace MeshCore.Windows.Preview;

internal sealed class HfVirtualGrid<T> : DataGridView where T : class
{
    private readonly Func<T, object> _key;
    private readonly Func<T, object?>[] _display;
    private IReadOnlyList<T> _items = [];
    internal bool UpdatingItems { get; private set; }
    internal T? SelectedItem => ItemAt(CurrentCell?.RowIndex ?? -1);

    internal HfVirtualGrid(Func<T, object> key, params (string Heading, Func<T, object?> Value)[] columns)
    {
        _key = key;
        _display = columns.Select(column => column.Value).ToArray();
        Dock = DockStyle.Fill;
        ReadOnly = VirtualMode = true;
        AllowUserToAddRows = AllowUserToDeleteRows = MultiSelect = RowHeadersVisible = false;
        SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        DoubleBuffered = true;
        foreach (var column in columns)
            Columns.Add(new DataGridViewTextBoxColumn { HeaderText = column.Heading, Width = 125, SortMode = DataGridViewColumnSortMode.NotSortable });
        Columns[^1].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        CellValueNeeded += (_, args) =>
        {
            if (args.ColumnIndex < _display.Length && ItemAt(args.RowIndex) is { } item) args.Value = _display[args.ColumnIndex](item);
        };
    }

    internal T? ItemAt(int index) => index >= 0 && index < _items.Count ? _items[index] : null;

    internal void SetItems(IReadOnlyList<T> items)
    {
        if (_items.SequenceEqual(items)) return;
        int top = FirstDisplayedScrollingRowIndex;
        object? topKey = top > 0 && ItemAt(top) is { } first ? _key(first) : null;
        object? selectedKey = SelectedItem is { } previous ? _key(previous) : null;
        UpdatingItems = true;
        try
        {
            _items = items;
            RowCount = items.Count;
            if (selectedKey is not null) SelectItem(selectedKey);
            if (items.Count > 0 && top >= 0)
            {
                int index = topKey is not null ? IndexOf(topKey) : 0;
                FirstDisplayedScrollingRowIndex = index >= 0 ? index : Math.Min(top, items.Count - 1);
            }
            Invalidate();
        }
        finally { UpdatingItems = false; }
    }

    internal void SelectItem(object key)
    {
        int index = IndexOf(key);
        if (index >= 0 && CurrentCell?.RowIndex != index) CurrentCell = Rows[index].Cells[0];
    }

    private int IndexOf(object key)
    {
        for (int index = 0; index < _items.Count; index++)
            if (Equals(_key(_items[index]), key)) return index;
        return -1;
    }
}
