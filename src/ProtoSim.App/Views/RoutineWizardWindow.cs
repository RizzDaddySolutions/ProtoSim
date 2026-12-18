using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProtoSim.App.Controls;
using ProtoSim.App.Platform;
using ProtoSim.App.ViewModels;
using ProtoSim.Core.Data;
using ProtoSim.Core.Diagnostics;
using ProtoSim.Core.Logic;
using ProtoSim.Core.Project;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;

namespace ProtoSim.App.Views;

/// <summary>Edits a routine without creating project devices or links.</summary>
public sealed class RoutineWizardWindow : Window
{
    private readonly MainViewModel _main;
    private readonly RoutineTemplate _draft;
    private readonly ComboBox _protocol = new() { MinWidth = 250 };
    private readonly PropertyGrid _settingsGrid = new() { LabelWidth = 180 };
    private readonly TextBox _name = new();
    private readonly TextBox _interval = new();
    private readonly TextBox _parameters = new() { AcceptsReturn = true, MinHeight = 90, PlaceholderText = "Unit=1" };
    private readonly ComboBox _logic = new() { MinWidth = 250 };
    private readonly StackPanel _points = new() { Spacing = 6 };
    private readonly TextBlock _error = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
    private object? _settings;
    private IProtocolPlugin? _plugin;
    private readonly List<RoutinePoint> _pointModels;
    private readonly List<ProgramChoice> _programs;

    private sealed record ProgramChoice(string Name, string? Id);
    private sealed record BrowseChoice(BrowsedTag Tag)
    {
        public string Display => $"{Tag.Path}   ·   {Tag.DataType?.ToString() ?? "unsupported"}   ·   {(Tag.CanWrite == true ? "writable" : Tag.CanWrite == false ? "read only" : "access unknown")}" + (Tag.Problem == null ? "" : $"   ·   {Tag.Problem}");
    }

    public RoutineTemplate? Result { get; private set; }

    public RoutineWizardWindow(MainViewModel main, RoutineTemplate? source)
    {
        _main = main;
        _draft = source == null ? new RoutineTemplate() : (RoutineTemplate)ProjectSerializer.FromElement(ProjectSerializer.ToElement(source), typeof(RoutineTemplate))!;
        _pointModels = _draft.Points;
        Title = source == null ? "New simulation routine" : "Edit simulation routine";
        Width = 1000; Height = 780; MinWidth = 760; MinHeight = 550;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _name.Text = _draft.Name;
        _interval.Text = _draft.IntervalMs.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _parameters.Text = string.Join("\n", _draft.Parameters.Select(p => p.Name + "=" + p.Default));
        _programs = [new("No logic", null), new("Create a new blank diagram", "<new>"), .. main.Logic.Programs.Select(p => new ProgramChoice(p.Name, p.Id))];
        _logic.ItemsSource = _programs; _logic.DisplayMemberBinding = new Avalonia.Data.Binding("Name");
        _logic.SelectedItem = _programs.FirstOrDefault(p => p.Id == _draft.ProgramId) ?? _programs[0];
        _protocol.ItemsSource = main.Catalog.Plugins.Where(p => p.SupportsLinks && p.SupportsClient).ToList();
        _protocol.DisplayMemberBinding = new Avalonia.Data.Binding("DisplayName");
        _protocol.SelectionChanged += (_, _) => ChangeProtocol();
        _protocol.SelectedItem = main.Catalog.Find(_draft.PluginId) ?? (_protocol.ItemsSource as IEnumerable<IProtocolPlugin>)?.FirstOrDefault();

        var root = new DockPanel { Margin = new Thickness(22) };
        var title = new TextBlock { Text = "Routine wizard", FontSize = 23, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(title, Dock.Top); root.Children.Add(title);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        var save = new Button { Content = "Save template" }; save.Classes.Add("accent"); save.Click += Save;
        var cancel = new Button { Content = "Cancel" }; cancel.Click += (_, _) => Close(false);
        footer.Children.Add(save); footer.Children.Add(cancel); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        DockPanel.SetDock(_error, Dock.Bottom); root.Children.Add(_error);
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(Label("1. Name and endpoint"));
        content.Children.Add(Row("Routine name", _name));
        content.Children.Add(Row("Protocol", _protocol));
        content.Children.Add(new TextBlock { Text = "Connection credentials are saved in the project file. Protect the file accordingly.", TextWrapping = TextWrapping.Wrap });
        content.Children.Add(_settingsGrid);
        content.Children.Add(Label("2. Endpoint points"));
        content.Children.Add(new TextBlock { Text = "Browse OPC UA or add addresses manually (Modbus has no standard tag browse). Input = write; output = display. All points, including inputs, must be readable. Check server permissions before writing.", TextWrapping = TextWrapping.Wrap });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var browse = new Button { Content = "Browse endpoint…" }; browse.Click += Browse;
        var add = new Button { Content = "Add address" }; add.Click += (_, _) => { _pointModels.Add(new RoutinePoint { Name = $"Point{_pointModels.Count + 1}", DataType = TagDataType.Float32, Output = true }); RebuildPoints(); };
        actions.Children.Add(browse); actions.Children.Add(add); content.Children.Add(actions); content.Children.Add(_points);
        content.Children.Add(Label("3. Parameters and logic"));
        content.Children.Add(new TextBlock { Text = "One parameter per line: Name=default. Use {Name} in endpoint addresses. Instance values override defaults; leave the default empty to require an instance value.", TextWrapping = TextWrapping.Wrap });
        content.Children.Add(_parameters);
        content.Children.Add(Row("Logic diagram", _logic));
        content.Children.Add(new TextBlock { Text = "In the logic designer, Tag in/out blocks refer to point names, not project tags. A newly created diagram is empty; edit it in the Logic designer. It has no project-logic instance and runs only from this panel.", TextWrapping = TextWrapping.Wrap });
        content.Children.Add(Row("Poll and logic interval (ms)", _interval));
        root.Children.Add(new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        Content = root; RebuildPoints();
    }

    private static TextBlock Label(string text) => new() { Text = text, FontSize = 16, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 12, 0, 0) };
    private static Control Row(string label, Control field)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("190,*") };
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(field, 1); row.Children.Add(field); return row;
    }

    private void ChangeProtocol()
    {
        if (_protocol.SelectedItem is not IProtocolPlugin plugin) return;
        _plugin = plugin;
        _settings = plugin.Id == _draft.PluginId && plugin.ClientSettingsType != null
            ? ProjectSerializer.FromElement(_draft.Settings, plugin.ClientSettingsType) ?? plugin.CreateClientSettings()
            : plugin.CreateClientSettings();
        _settingsGrid.SelectedObject = _settings;
    }

    private void RebuildPoints()
    {
        _points.Children.Clear();
        foreach (var point in _pointModels.ToList())
        {
            var card = new Border { Padding = new Thickness(10), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), BorderBrush = Brushes.Gray };
            var stack = new StackPanel { Spacing = 5 };
            var name = new TextBox { Text = point.Name, PlaceholderText = "Point name" };
            name.TextChanged += (_, _) => point.Name = name.Text ?? "";
            var address = new TextBox { Text = point.Address, PlaceholderText = "Endpoint address (may contain {parameters})" };
            address.TextChanged += (_, _) => point.Address = address.Text ?? "";
            var type = new ComboBox { ItemsSource = Enum.GetValues<TagDataType>(), SelectedItem = point.DataType, MinWidth = 130 };
            type.SelectionChanged += (_, _) => { if (type.SelectedItem is TagDataType t) point.DataType = t; };
            var order = new ComboBox { ItemsSource = Enum.GetValues<WordOrder>(), SelectedItem = point.WordOrder, MinWidth = 100 };
            order.SelectionChanged += (_, _) => { if (order.SelectedItem is WordOrder o) point.WordOrder = o; };
            var input = new CheckBox { Content = "Input (write)", IsChecked = point.Input, VerticalAlignment = VerticalAlignment.Center };
            input.IsCheckedChanged += (_, _) => point.Input = input.IsChecked == true;
            var output = new CheckBox { Content = "Output (display)", IsChecked = point.Output, VerticalAlignment = VerticalAlignment.Center };
            output.IsCheckedChanged += (_, _) => point.Output = output.IsChecked == true;
            var remove = new Button { Content = "Remove" }; remove.Click += (_, _) => { _pointModels.Remove(point); RebuildPoints(); };
            stack.Children.Add(Row("Name", name)); stack.Children.Add(Row("Address", address));
            var options = new WrapPanel();
            foreach (var control in new Control[] { type, order, input, output, remove }) { control.Margin = new Thickness(0, 0, 12, 0); options.Children.Add(control); }
            stack.Children.Add(options); card.Child = stack; _points.Children.Add(card);
        }
    }

    private async void Browse(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_plugin == null || _settings == null) return;
        var button = (Button)sender!; button.IsEnabled = false; _error.Text = "";
        try
        {
            await using var client = _plugin.CreateClient(_settings, new ClientContext(new TrafficLog()));
            if (client is not IProtocolTagBrowser browser) throw new NotSupportedException("This protocol does not support endpoint browsing. Add addresses manually.");
            var tags = await browser.BrowseTagsAsync();
            var chooser = new Window { Title = "Select endpoint variables", Width = 750, Height = 600, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var root = new DockPanel { Margin = new Thickness(18) };
            var hint = new TextBlock { Text = "Select variables to add (Ctrl/Shift for multiple). Unsupported types are shown but cannot be added.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(hint, Dock.Top); root.Children.Add(hint);
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 10, 0, 0) };
            var ok = new Button { Content = "Add selected" }; var cancel = new Button { Content = "Cancel" };
            ok.Click += (_, _) => chooser.Close(true); cancel.Click += (_, _) => chooser.Close(false);
            bar.Children.Add(ok); bar.Children.Add(cancel); DockPanel.SetDock(bar, Dock.Bottom); root.Children.Add(bar);
            var list = new ListBox { ItemsSource = tags.Select(t => new BrowseChoice(t)).ToList(), SelectionMode = SelectionMode.Multiple, DisplayMemberBinding = new Avalonia.Data.Binding("Display") };
            root.Children.Add(list); chooser.Content = root;
            if (!Modal.ShowDialog(chooser)) return;
            var selected = list.SelectedItems?.OfType<BrowseChoice>().ToList() ?? [];
            var unsupported = selected.Where(c => c.Tag.DataType == null || c.Tag.CanRead == false).ToList();
            if (unsupported.Count > 0) throw new InvalidOperationException("Some selected variables have unsupported types or are not readable. Choose only supported, readable values.");
            foreach (var choice in selected)
            {
                var t = choice.Tag;
                if (_pointModels.Any(p => string.Equals(p.Address, t.Address, StringComparison.OrdinalIgnoreCase))) continue;
                var name = t.Name; int n = 2;
                while (_pointModels.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))) name = $"{t.Name} {n++}";
                _pointModels.Add(new RoutinePoint { Name = name, Address = t.Address, DataType = t.DataType!.Value, Output = true });
            }
            RebuildPoints();
        }
        catch (Exception ex) { _error.Text = ex.Message; }
        finally { button.IsEnabled = true; }
    }

    private void Save(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_plugin == null || _settings == null) throw new InvalidOperationException("Choose a protocol.");
            var name = (_name.Text ?? "").Trim();
            if (name.Length == 0) throw new InvalidOperationException("Enter a routine name.");
            if (_main.Routines.Any(r => r.Id != _draft.Id && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("Routine names must be unique.");
            if (!int.TryParse(_interval.Text, out int ms) || ms is < 50 or > 3_600_000) throw new InvalidOperationException("Interval must be 50–3600000 ms.");
            var parameters = new List<LogicParameter>();
            foreach (var line in (_parameters.Text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = line.Split('=', 2); var key = parts[0].Trim();
                if (key.Length == 0 || key != LogicBinding.CleanName(key) || parameters.Any(p => string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException($"Invalid or duplicate parameter '{key}'.");
                parameters.Add(new LogicParameter { Name = key, Kind = LogicParameterKind.Text, Default = parts.Length == 2 ? parts[1].Trim() : "" });
            }
            if (_pointModels.Count == 0) throw new InvalidOperationException("Add at least one endpoint point.");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in _pointModels)
            {
                p.Name = p.Name.Trim(); p.Address = p.Address.Trim();
                if (p.Name.Length == 0 || !names.Add(p.Name)) throw new InvalidOperationException("Point names must be nonempty and unique.");
                if (p.Address.Length == 0 || (!p.Input && !p.Output)) throw new InvalidOperationException($"{p.Name}: enter an address and select input or output.");
                foreach (var reference in LogicBinding.References(p.Address))
                    if (!parameters.Any(x => string.Equals(x.Name, reference, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException($"{p.Name}: unknown parameter '{reference}'.");
            }
            var choice = _logic.SelectedItem as ProgramChoice ?? _programs[0];
            if (choice.Id == "<new>")
            {
                var program = new LogicProgram { Name = name + " logic" };
                _main.Logic.AddProgram(program, []);
                _draft.ProgramId = program.Id;
            }
            else _draft.ProgramId = choice.Id;
            _draft.Name = name; _draft.PluginId = _plugin.Id; _draft.Settings = ProjectSerializer.ToElement(_settings);
            _draft.IntervalMs = ms; _draft.Parameters = parameters; _draft.Points = _pointModels;
            Result = _draft; Close(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException) { _error.Text = ex.Message; }
    }
}
