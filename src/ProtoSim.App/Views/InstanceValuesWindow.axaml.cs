using Avalonia.Controls;
using Avalonia.Interactivity;
using ProtoSim.App.Platform;
using ProtoSim.App.ViewModels;

namespace ProtoSim.App.Views;

/// <summary>
/// One instance's parameter values as a table: one row per parameter, so a program can have dozens of them.
/// Each row shows what the value resolves to (references to other parameters filled in) and whether it binds.
/// </summary>
public partial class InstanceValuesWindow : Window
{
    private InstanceViewModel? _instance;

    public InstanceValuesWindow()
    {
        InitializeComponent();
        CloseButton.Click += (_, _) => Close(true);
        FilterBox.TextChanged += (_, _) => ApplyFilter();
        ProblemsOnly.IsCheckedChanged += (_, _) => ApplyFilter();
        InstancePicker.SelectionChanged += (_, _) => { if (InstancePicker.SelectedItem is InstanceViewModel i) ShowInstance(i); };
        PreviousButton.Click += (_, _) => Step(-1);
        NextButton.Click += (_, _) => Step(1);
        Opened += (_, _) => FilterBox.Focus();
    }

    /// <summary>Opens the table for <paramref name="instance"/>; edits apply as they are made.</summary>
    public static void Show(InstanceViewModel instance)
    {
        var w = new InstanceValuesWindow();
        w.InstancePicker.ItemsSource = instance.Program.Instances;
        w.InstancePicker.SelectedItem = instance;
        w.ShowInstance(instance);
        Modal.ShowDialog(w);
    }

    private void ShowInstance(InstanceViewModel instance)
    {
        if (_instance != null) _instance.PropertyChanged -= OnInstanceChanged;
        _instance = instance;
        _instance.PropertyChanged += OnInstanceChanged;
        Title = $"Values · {instance.Name}";
        Heading.Text = instance.Name;
        SubHeading.Text = $"Instance of {instance.Program.Name} · {instance.Arguments.Count} parameters";
        var list = instance.Program.Instances;
        int index = list.IndexOf(instance);
        PreviousButton.IsEnabled = index > 0;
        NextButton.IsEnabled = index >= 0 && index < list.Count - 1;
        ApplyFilter();
        UpdateBlockProblems();
    }

    private void OnInstanceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InstanceViewModel.BlockProblems)) UpdateBlockProblems();
        if (e.PropertyName == nameof(InstanceViewModel.Name)) Heading.Text = _instance?.Name;
    }

    private void UpdateBlockProblems()
    {
        var text = _instance?.BlockProblems ?? string.Empty;
        BlockProblems.Text = text.Length == 0 ? string.Empty : "Blocks that won't bind:\n" + text;
        BlockProblems.IsVisible = text.Length > 0;
    }

    private void Step(int delta)
    {
        if (_instance == null) return;
        var list = _instance.Program.Instances;
        int i = list.IndexOf(_instance) + delta;
        if (i >= 0 && i < list.Count) InstancePicker.SelectedItem = list[i];
    }

    private void ApplyFilter()
    {
        if (_instance == null) return;
        var filter = (FilterBox.Text ?? string.Empty).Trim();
        bool problemsOnly = ProblemsOnly.IsChecked == true;
        Rows.ItemsSource = _instance.Arguments
            .Where(a => filter.Length == 0 || a.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                        || a.Description.Contains(filter, StringComparison.OrdinalIgnoreCase)
                        || a.Value.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Where(a => !problemsOnly || a.HasProblem)
            .ToList();
    }

    private void OnPickTag(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ArgumentViewModel a) a.PickTag();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_instance != null) _instance.PropertyChanged -= OnInstanceChanged;
        base.OnClosed(e);
    }
}
