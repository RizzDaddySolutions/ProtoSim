using Avalonia.Controls;
using ProtoSim.Remote.ViewModels;

namespace ProtoSim.Remote.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // Rows being edited aren't overwritten by the once-a-second refresh.
        TagGrid.BeginningEdit += (_, e) => { if (e.Row.DataContext is TagRow r) r.IsEditing = true; };
        TagGrid.CellEditEnded += (_, e) => { if (e.Row.DataContext is TagRow r) r.IsEditing = false; };
    }
}
