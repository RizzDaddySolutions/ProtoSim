using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using ProtoSim.App.Platform;
using ProtoSim.Core.Simulation;

namespace ProtoSim.App.Views;

public sealed class RoutineParametersWindow : Window
{
    private RoutineParametersWindow(RoutineTemplate template, RoutineInstance instance)
    {
        Title = $"Parameters · {instance.Name}";
        Width = 600; Height = 450; MinWidth = 450; MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(22) };
        var title = new TextBlock { Text = "Instance parameters", FontSize = 21, Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(title, Dock.Top); root.Children.Add(title);
        var fields = new Dictionary<string, TextBox>(StringComparer.OrdinalIgnoreCase);
        var rows = new StackPanel { Spacing = 8 };
        rows.Children.Add(new TextBlock { Text = "Leave blank to use the template default. Values may refer to other parameters using {Name}.", TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        foreach (var parameter in template.Parameters)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("180,*") };
            row.Children.Add(new TextBlock { Text = parameter.Name, VerticalAlignment = VerticalAlignment.Center });
            var box = new TextBox { Text = instance.Arguments.GetValueOrDefault(parameter.Name, ""), PlaceholderText = parameter.Default };
            Grid.SetColumn(box, 1); row.Children.Add(box); rows.Children.Add(row);
            fields.Add(parameter.Name, box);
        }
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        var save = new Button { Content = "Save" }; var cancel = new Button { Content = "Cancel" };
        save.Click += (_, _) =>
        {
            instance.Arguments = fields.Where(p => !string.IsNullOrWhiteSpace(p.Value.Text))
                .ToDictionary(p => p.Key, p => p.Value.Text!.Trim(), StringComparer.OrdinalIgnoreCase);
            Close(true);
        };
        cancel.Click += (_, _) => Close(false);
        bar.Children.Add(save); bar.Children.Add(cancel); DockPanel.SetDock(bar, Dock.Bottom); root.Children.Add(bar);
        root.Children.Add(new ScrollViewer { Content = rows }); Content = root;
    }

    public static bool Edit(RoutineTemplate template, RoutineInstance instance) => Modal.ShowDialog(new RoutineParametersWindow(template, instance));
}
