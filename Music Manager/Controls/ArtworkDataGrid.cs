using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MusicManager.Controls;

public sealed class ArtworkDataGrid : DataGrid
{
    private object rangeAnchor;

    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        if (SelectedItems.Count == 0) rangeAnchor = null;
        base.OnSelectionChanged(e);
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        if (e.Handled || e.OriginalSource is not DependencyObject source ||
            ContainerFromElement(this, source) is not DataGridRow row || row.Item is MusicTrack { IsRenaming: true }) return;

        ModifierKeys modifiers = Keyboard.Modifiers;
        if (modifiers == ModifierKeys.None && row.IsSelected)
        {
            UnselectAll();
            e.Handled = true;
        }
        else if (modifiers == ModifierKeys.Shift || modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            SelectRange(row.Item, (modifiers & ModifierKeys.Control) != 0);
            if (!IsKeyboardFocusWithin) Focus();
            e.Handled = true;
        }
        else
        {
            rangeAnchor = row.Item;
        }
    }

    private void SelectRange(object item, bool extend)
    {
        if (rangeAnchor == null || !SelectedItems.Contains(rangeAnchor))
            rangeAnchor = SelectedItem ?? item;

        int end = Items.IndexOf(item);
        int start = Items.IndexOf(rangeAnchor);
        int first = Math.Min(start, end);
        int count = Math.Abs(end - start) + 1;
        SetSelection(Enumerable.Range(first, count).Select(index => Items[index]), extend);
    }

    internal void SetSelection(IEnumerable<object> items, bool extend = false)
    {
        BeginUpdateSelectedItems();
        try
        {
            if (!extend) SelectedItems.Clear();
            foreach (object item in items) SelectedItems.Add(item);
        }
        finally { EndUpdateSelectedItems(); }
    }
}
