using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ProtoSim.App.Platform;
using ProtoSim.App.ViewModels;

namespace ProtoSim.App.Views;

public partial class DeviceView : UserControl
{
    public DeviceView()
    {
        InitializeComponent();
        TagGrid.AddHandler(KeyDownEvent, OnTagGridKeyDown, RoutingStrategies.Tunnel);
        TagGrid.AddHandler(PointerPressedEvent, OnTagGridPointerPressed, RoutingStrategies.Tunnel);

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
            SettingsGrid.GroupAccessory = EndpointRow;
        };
        SettingsGrid.PropertyValueChanged += (_, _) => (DataContext as DeviceViewModel)?.RefreshClientEndpoint();
    }

    // ---- Rename with the pencil button ----

    private bool _renaming;

    private void BeginRename()
    {
        if (DataContext is not DeviceViewModel device) return;
        _renaming = true;
        NameBox.Text = device.Name;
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
        if (save && name.Length > 0 && DataContext is DeviceViewModel device) device.Name = name;
        NameBox.IsVisible = false;
        NameText.IsVisible = RenameButton.IsVisible = true;
    }

    // ---- Server tab: the resulting endpoint URL, in the plugin's endpoint group ----

    private Control? EndpointRow(string group)
    {
        if (DataContext is not DeviceViewModel { HasClientEndpoint: true } device ||
            !string.Equals(device.Plugin.ClientEndpointGroup, group, StringComparison.Ordinal)) return null;
        var text = new SelectableTextBlock
        {
            FontFamily = this.TryFindResource("MonoFont", out var f) && f is Avalonia.Media.FontFamily mono ? mono : Avalonia.Media.FontFamily.Default,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            TextWrapping = Avalonia.Media.TextWrapping.NoWrap,
            [!SelectableTextBlock.TextProperty] = new Avalonia.Data.Binding(nameof(DeviceViewModel.ClientEndpoint)),
        };
        var icon = new PathIcon { Width = 14, Height = 14 };
        if (this.TryFindResource("IconCopy", out var geometry) && geometry is Avalonia.Media.Geometry g) icon.Data = g;
        var copy = new Button
        {
            Content = icon, Padding = new Avalonia.Thickness(7), Margin = new Avalonia.Thickness(8, 0, 0, 0),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Command = device.CopyClientEndpointCommand,
        };
        ToolTip.SetTip(copy, "Copy the endpoint address to paste into an external OPC UA client");
        // The copy icon sits right after the address.
        var panel = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, DataContext = device, Margin = new Avalonia.Thickness(0, 0, 0, 6) };
        panel.Children.Add(text);
        panel.Children.Add(copy);
        return SettingsGrid.LabeledRow("Endpoint URL", panel);
    }

    private Window? OwnerWindow => TopLevel.GetTopLevel(this) as Window;

    private void OnTagSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is DeviceViewModel device)
            device.SelectedTags = TagGrid.SelectedItems.OfType<TagViewModel>().ToList();
    }

    /// <summary>Right-clicking a row outside the selection selects just that row; inside it keeps the multi-selection.</summary>
    private void OnTagGridPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(TagGrid).Properties.IsRightButtonPressed) return;
        var row = (e.Source as Control)?.FindAncestorOfType<DataGridRow>(true);
        if (row?.DataContext is TagViewModel tag && !TagGrid.SelectedItems.Contains(tag)) TagGrid.SelectedItem = tag;
    }

    private void OnTagContextMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        int n = TagGrid.SelectedItems.Count;
        if (n == 0) { e.Cancel = true; return; }
        DeleteTagsItem.Header = n > 1 ? $"_Delete {n} Tags" : "_Delete Tag";
    }

    private void OnRemoveSelectedTags(object? sender, RoutedEventArgs e) => RemoveSelectedTags();

    private void OnToggleVisibleWritable(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DeviceViewModel device) device.SetVisibleWritable(device.AllVisibleWritable != true);
        e.Handled = true;
    }

    private void OnToggleVisibleSimulated(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DeviceViewModel device) device.SetVisibleSimulated(device.AllVisibleSimulated != true);
        e.Handled = true;
    }

    private void OnTagGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || e.KeyModifiers != KeyModifiers.None) return;
        // While a cell is being edited, Delete belongs to the text box.
        if (TagGrid.SelectedItems.OfType<IEditableRow>().Any(r => r.IsEditing) || e.Source is TextBox { IsReadOnly: false }) return;
        RemoveSelectedTags();
        e.Handled = true;
    }

    /// <summary>Removes every selected tag; asks first when there is more than one.</summary>
    private void RemoveSelectedTags()
    {
        if (DataContext is not DeviceViewModel device) return;
        var tags = TagGrid.SelectedItems.OfType<TagViewModel>().ToList();
        if (tags.Count == 0) return;
        if (tags.Count > 1)
        {
            string message = $"Remove {tags.Count} tags from '{device.Name}'? This cannot be undone.";
            if (MessageDialog.Show(message, "Remove Tags?", MessageBoxButton.YesNo, MessageBoxImage.Warning, OwnerWindow) != MessageBoxResult.Yes) return;
        }
        device.RemoveTags(tags);
    }

    private static MainViewModel? Main => Modal.MainWindow?.DataContext as MainViewModel;

    /// <summary>Add to node…: assigns the selected tags to an equipment node the user picks.</summary>
    private void OnAddTagsToNode(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DeviceViewModel device || Main is not { } main) return;
        var references = TagGrid.SelectedItems.OfType<TagViewModel>().Select(t => ProjectTagDirectory.Reference(device, t.Tag)).ToList();
        if (references.Count == 0)
        {
            MessageDialog.Show("Select the tags to add first. Shift+click selects a range, Ctrl+click adds or removes single tags.", "Add to Node", owner: OwnerWindow);
            return;
        }
        main.Equipment.AddTagsToNode(references);
    }

    /// <summary>Build equipment: builds equipment nodes from the names of this simulator's tags.</summary>
    private void OnBuildEquipment(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DeviceViewModel device || Main is not { } main) return;
        main.Equipment.BuildFromTagNames(device.Tags.Select(t => (ProjectTagDirectory.Reference(device, t.Tag), t.Tag.Name)).ToList());
    }

    private void OnClearAllTags(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DeviceViewModel { Tags.Count: > 0 } device) return;
        string message = $"This will permanently remove all {device.Tags.Count} tags from '{device.Name}'. This cannot be undone. Continue?";
        if (MessageDialog.Show(message, "Clear All Tags?", MessageBoxButton.YesNo, MessageBoxImage.Warning, OwnerWindow) != MessageBoxResult.Yes) return;
        device.RemoveAllTags();
    }

    private void OnTagValueGotFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TagViewModel row }) row.IsEditing = true;
    }

    private void OnTagValueLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TagViewModel row }) row.IsEditing = false;
    }

    // Live values refresh several times a second; pause refreshing the row being edited
    // so the user's typing isn't overwritten.
    private void OnPreparingCellForEdit(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (e.Row.DataContext is IEditableRow row) row.IsEditing = true;
    }

    private void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.Row.DataContext is IEditableRow row) row.IsEditing = false;
    }
}
