using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using ProtoSim.App.Controls;
using ProtoSim.App.ViewModels;

namespace ProtoSim.App.Views;

public partial class ClientView : UserControl
{
    public ClientView()
    {
        InitializeComponent();
        RenameButton.Click += (_, _) => BeginRename();
        NameText.DoubleTapped += (_, _) => BeginRename();
        NameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { EndRename(save: true); e.Handled = true; }
            else if (e.Key == Key.Escape) { EndRename(save: false); e.Handled = true; }
        };
        NameBox.LostFocus += (_, _) => EndRename(save: true);
        DataContextChanged += (_, _) =>
        {
            EndRename(save: false);
            BindClient();
        };
        AttachedToVisualTree += (_, _) => BindClient();
        DetachedFromVisualTree += (_, _) =>
        {
            if (_client != null) _client.PropertyChanged -= OnClientChanged;
            _client = null;
        };
        this.FindControl<PropertyGrid>("ConnectionSettings")!.PropertyValueChanged += async (_, _) =>
        {
            if (DataContext is ClientViewModel client) await client.ResetConnectionAsync();
        };
    }

    private bool _renaming;
    private ClientViewModel? _client;

    private void BindClient()
    {
        if (_client != null) _client.PropertyChanged -= OnClientChanged;
        _client = DataContext as ClientViewModel;
        if (_client != null) _client.PropertyChanged += OnClientChanged;
        UpdateColumns();
    }

    private void OnClientChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ClientViewModel.ShowAllowWrites)) UpdateColumns();
    }

    private void UpdateColumns()
    {
        foreach (var column in RemoteTagGrid.Columns)
        {
            column.IsVisible = column.Header switch
            {
                "Word Order" => _client?.SupportsWordOrder == true,
                "Allow Writes" => _client?.ShowAllowWrites == true,
                "Remote Writeable" => _client?.SupportsWrites == true,
                _ => true,
            };
        }
        foreach (var column in BrowseGrid.Columns)
            if (Equals(column.Header, "Writeable")) column.IsVisible = _client?.SupportsWrites == true;
    }

    private void BeginRename()
    {
        if (DataContext is not ClientViewModel client) return;
        _renaming = true;
        NameBox.Text = client.Name;
        NameText.IsVisible = RenameButton.IsVisible = false;
        NameBox.IsVisible = true;
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void EndRename(bool save)
    {
        if (!_renaming) return;
        _renaming = false;
        var name = (NameBox.Text ?? string.Empty).Trim();
        if (save && name.Length > 0 && DataContext is ClientViewModel client) client.Name = name;
        NameBox.IsVisible = false;
        NameText.IsVisible = RenameButton.IsVisible = true;
    }
}
