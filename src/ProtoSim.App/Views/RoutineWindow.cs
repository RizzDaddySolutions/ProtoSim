using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using ProtoSim.App.Platform;
using ProtoSim.App.ViewModels;
using ProtoSim.Core.Simulation;

namespace ProtoSim.App.Views;

/// <summary>Manage client-side routine templates and their instances.</summary>
public sealed class RoutineWindow : Window
{
    private readonly MainViewModel _main;
    private readonly ListBox _templates = new();
    private readonly ListBox _instances = new();
    private readonly Dictionary<string, RoutinePanelWindow> _panels = new(StringComparer.Ordinal);
    private bool _closing;

    public RoutineWindow(MainViewModel main)
    {
        _main = main;
        Title = "Simulation routines";
        Width = 900; Height = 620; MinWidth = 720; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(24) };
        var heading = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 16) };
        heading.Children.Add(new TextBlock { Text = "Simulation routines", FontSize = 24, FontWeight = Avalonia.Media.FontWeight.SemiBold });
        heading.Children.Add(new TextBlock { Text = "Direct endpoint clients; no simulated tags or network links are required.", TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        DockPanel.SetDock(heading, Dock.Top); root.Children.Add(heading);
        var close = Button("Close", (_, _) => Close());
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 12, 0, 0);
        DockPanel.SetDock(close, Dock.Bottom); root.Children.Add(close);
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,16,*") };
        columns.Children.Add(Column("TEMPLATES", _templates,
            Button("New wizard…", New), Button("Edit…", Edit), Button("Edit diagram", EditDiagram), Button("Delete", Delete)));
        var right = Column("INSTANCES", _instances,
            Button("Add…", AddInstance), Button("Parameters…", EditInstance), Button("Run panel…", Run), Button("Delete", DeleteInstance));
        Grid.SetColumn(right, 2); columns.Children.Add(right);
        root.Children.Add(columns); Content = root;
        _templates.SelectionChanged += (_, _) => RefreshInstances();
        RefreshTemplates();
    }

    private static Button Button(string text, EventHandler<Avalonia.Interactivity.RoutedEventArgs> action)
    {
        var b = new Button { Content = text }; b.Click += action; return b;
    }

    private static Control Column(string title, ListBox list, params Button[] buttons)
    {
        var dock = new DockPanel();
        var label = new TextBlock { Text = title, FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(label, Dock.Top); dock.Children.Add(label);
        var bar = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var b in buttons) { b.Margin = new Thickness(0, 0, 6, 6); bar.Children.Add(b); }
        DockPanel.SetDock(bar, Dock.Bottom); dock.Children.Add(bar);
        list.DisplayMemberBinding = new Avalonia.Data.Binding("Name"); dock.Children.Add(list);
        return dock;
    }

    private RoutineTemplate? SelectedTemplate => _templates.SelectedItem as RoutineTemplate;
    private RoutineInstance? SelectedInstance => _instances.SelectedItem as RoutineInstance;

    private void RefreshTemplates(RoutineTemplate? select = null)
    {
        _templates.ItemsSource = _main.Routines.ToList();
        _templates.SelectedItem = select ?? _main.Routines.FirstOrDefault();
        RefreshInstances();
    }
    private void RefreshInstances(RoutineInstance? select = null)
    {
        var items = _main.RoutineInstances.Where(i => i.TemplateId == SelectedTemplate?.Id).ToList();
        _instances.ItemsSource = items;
        _instances.SelectedItem = select ?? items.FirstOrDefault();
    }

    private void New(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var wizard = new RoutineWizardWindow(_main, null);
        if (!Modal.ShowDialog(wizard) || wizard.Result == null) return;
        _main.Routines.Add(wizard.Result);
        RefreshTemplates(wizard.Result);
    }
    private void Edit(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (SelectedTemplate is not { } old || !CanEdit(old)) return;
        var wizard = new RoutineWizardWindow(_main, old);
        if (!Modal.ShowDialog(wizard) || wizard.Result == null) return;
        _main.Routines[_main.Routines.IndexOf(old)] = wizard.Result;
        RefreshTemplates(wizard.Result);
    }
    private void EditDiagram(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_panels.Count > 0)
        {
            MessageDialog.Show("Stop all routine panels before opening the logic designer.", "Simulation routines", MessageBoxButton.OK, MessageBoxImage.Information, this);
            return;
        }
        if (SelectedTemplate?.ProgramId is not { } id || _main.Logic.Programs.FirstOrDefault(p => p.Id == id) is not { } program)
        {
            MessageDialog.Show("This routine has no available logic diagram. Attach or create one in Edit.", "Simulation routines", MessageBoxButton.OK, MessageBoxImage.Information, this);
            return;
        }
        _main.Logic.SelectedProgram = program;
        Close();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _main.ShowLogicCommand.Execute(null));
    }
    private void Delete(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (SelectedTemplate is not { } t || !CanEdit(t) || !MessageDialog.Confirm($"Delete routine '{t.Name}' and its instances?")) return;
        _main.RoutineInstances.RemoveAll(i => i.TemplateId == t.Id);
        _main.Routines.Remove(t); RefreshTemplates();
    }
    private void AddInstance(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (SelectedTemplate is not { } t) return;
        var name = TextPromptDialog.Ask("New routine instance", "Instance name", t.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        var instance = new RoutineInstance { Name = name.Trim(), TemplateId = t.Id };
        if (!RoutineParametersWindow.Edit(t, instance)) return;
        _main.RoutineInstances.Add(instance); RefreshInstances(instance);
    }
    private void EditInstance(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (SelectedTemplate is { } t && SelectedInstance is { } i && CanEditInstance(i)) RoutineParametersWindow.Edit(t, i);
    }
    private void DeleteInstance(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (SelectedInstance is not { } i || !CanEditInstance(i) || !MessageDialog.Confirm($"Delete instance '{i.Name}'?")) return;
        _main.RoutineInstances.Remove(i); RefreshInstances();
    }

    private bool CanEdit(RoutineTemplate template)
    {
        if (!_main.RoutineInstances.Any(i => i.TemplateId == template.Id && _panels.ContainsKey(i.Id))) return true;
        MessageDialog.Show("Stop this template's running panels before editing it.", "Simulation routines", MessageBoxButton.OK, MessageBoxImage.Information, this);
        return false;
    }
    private bool CanEditInstance(RoutineInstance instance)
    {
        if (!_panels.ContainsKey(instance.Id)) return true;
        MessageDialog.Show("Stop this instance's panel before editing it.", "Simulation routines", MessageBoxButton.OK, MessageBoxImage.Information, this);
        return false;
    }
    private void Run(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (SelectedTemplate is not { } t || SelectedInstance is not { } i) return;
        if (_panels.TryGetValue(i.Id, out var existing)) { existing.Activate(); return; }
        try
        {
            var plugin = _main.Catalog.Find(t.PluginId) ?? throw new InvalidOperationException($"Protocol '{t.PluginId}' is not installed.");
            var program = t.ProgramId == null ? null : _main.Logic.Programs.FirstOrDefault(p => p.Id == t.ProgramId)?.ToModel().Clone();
            var runner = new RoutineRunner(t, i, plugin, program);
            var panel = new RoutinePanelWindow(i.Name, runner);
            _panels.Add(i.Id, panel);
            panel.Closed += (_, _) => _panels.Remove(i.Id);
            panel.Show(this);
        }
        catch (Exception ex)
        {
            MessageDialog.Show(ex.Message, "Cannot run routine", MessageBoxButton.OK, MessageBoxImage.Error, this);
        }
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_panels.Count == 0) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        var waiting = new List<Task>();
        foreach (var panel in _panels.Values.ToList())
        {
            var done = new TaskCompletionSource();
            panel.Closed += (_, _) => done.TrySetResult();
            waiting.Add(done.Task);
            panel.Close();
        }
        await Task.WhenAll(waiting);
        Close();
    }
}
