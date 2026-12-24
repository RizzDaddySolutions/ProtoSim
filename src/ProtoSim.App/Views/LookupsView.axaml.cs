using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ProtoSim.App.ViewModels;

namespace ProtoSim.App.Views;

/// <summary>The Lookup Tables page.</summary>
public partial class LookupsView : UserControl
{
    public LookupsView()
    {
        InitializeComponent();
        TableGrid.SelectionChanged += (_, _) => { if (TableGrid.SelectedItem == null) SelectTableRow(); };
        Loaded += (_, _) => SelectTableRow();
    }

    /// <summary>Selects the current table's row again after the grid lost it, such as when the page is shown.</summary>
    private void SelectTableRow() => Dispatcher.UIThread.Post(() =>
    {
        if (DataContext is LookupsViewModel { SelectedTable: { } table } && TableGrid.SelectedItem == null) TableGrid.SelectedItem = table;
    }, DispatcherPriority.Background);

    /// <summary>Adds a value and starts editing it, so a list can be typed in without double-clicking each row.</summary>
    private void OnAddValue(object? sender, RoutedEventArgs e)
    {
        ValueGrid.CommitEdit();
        if ((DataContext as LookupsViewModel)?.AddValue() is not { } row) return;
        Dispatcher.UIThread.Post(() =>
        {
            var column = ValueGrid.Columns[1];
            ValueGrid.SelectedItem = row;
            ValueGrid.ScrollIntoView(row, column);
            ValueGrid.CurrentColumn = column;
            ValueGrid.Focus();
            ValueGrid.BeginEdit();
        }, DispatcherPriority.Background);
    }
}
