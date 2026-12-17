using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;

namespace ProtoSim.App.Controls;

/// <summary>Generic editor for plugin settings objects. Groups by [Display(GroupName)], validates with [Range] etc.</summary>
public sealed class PropertyGrid : UserControl
{
    public static readonly StyledProperty<object?> SelectedObjectProperty =
        AvaloniaProperty.Register<PropertyGrid, object?>(nameof(SelectedObject));

    public static readonly StyledProperty<double> LabelWidthProperty =
        AvaloniaProperty.Register<PropertyGrid, double>(nameof(LabelWidth), 190);

    public static readonly StyledProperty<bool> UseCardsProperty =
        AvaloniaProperty.Register<PropertyGrid, bool>(nameof(UseCards));

    private readonly StackPanel _items = new();
    private Func<string, Control?>? _groupAccessory;

    static PropertyGrid()
    {
        SelectedObjectProperty.Changed.AddClassHandler<PropertyGrid>((g, _) => g.Rebuild());
        LabelWidthProperty.Changed.AddClassHandler<PropertyGrid>((g, _) => g.Rebuild());
        UseCardsProperty.Changed.AddClassHandler<PropertyGrid>((g, _) => g.Rebuild());
    }

    public PropertyGrid()
    {
        Grid.SetIsSharedSizeScope(_items, true);
        Content = new ScrollViewer { Content = _items, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    public object? SelectedObject { get => GetValue(SelectedObjectProperty); set => SetValue(SelectedObjectProperty, value); }
    public double LabelWidth { get => GetValue(LabelWidthProperty); set => SetValue(LabelWidthProperty, value); }

    /// <summary>Shows each group as a card with its name as a heading, instead of small section headers.</summary>
    public bool UseCards { get => GetValue(UseCardsProperty); set => SetValue(UseCardsProperty, value); }

    /// <summary>
    /// Optional extra row for a group, shown first in it (e.g. the resulting endpoint URL under "Endpoint").
    /// Called with each group name on every rebuild; return null for none.
    /// </summary>
    public Func<string, Control?>? GroupAccessory
    {
        get => _groupAccessory;
        set { _groupAccessory = value; Rebuild(); }
    }

    /// <summary>A row laid out like the grid's own: a label in the label column and <paramref name="content"/> beside it.</summary>
    public Control LabeledRow(string label, Control content)
    {
        var grid = new Grid { Margin = new Thickness(0, 3), ColumnDefinitions = LabelColumns() };
        grid.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) });
        Grid.SetColumn(content, 1);
        grid.Children.Add(content);
        return grid;
    }

    /// <summary>Raised whenever any property is changed through the grid.</summary>
    public event EventHandler? PropertyValueChanged;

    private void Rebuild()
    {
        _items.Children.Clear();
        foreach (var group in PropertyItem.For(SelectedObject).GroupBy(i => i.Category))
        {
            var rows = new StackPanel();
            if (UseCards)
            {
                var card = new Border { Child = rows, Margin = new Thickness(0, 0, 14, 12), Padding = new Thickness(18, 14, 18, 12) };
                card.Classes.Add("card");
                rows.Children.Add(new TextBlock { Text = group.Key, FontSize = 15, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
                _items.Children.Add(card);
            }
            else
            {
                var header = new TextBlock { Text = group.Key, Margin = new Thickness(0, 14, 0, 6) };
                header.Classes.Add("sectionHeader");
                _items.Children.Add(header);
                _items.Children.Add(rows);
            }
            if (_groupAccessory?.Invoke(group.Key) is { } accessory) rows.Children.Add(accessory);
            foreach (var item in group)
            {
                item.ValueChanged += (_, _) => PropertyValueChanged?.Invoke(this, EventArgs.Empty);
                rows.Children.Add(Row(item));
            }
        }
    }

    /// <summary>
    /// Label and editor columns. Every row shares the label column's width (the grid is a shared-size scope), so it is
    /// as wide as the longest label and no label wraps; <see cref="LabelWidth"/> is the minimum.
    /// </summary>
    private ColumnDefinitions LabelColumns() =>
    [
        new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "PropertyLabel", MinWidth = LabelWidth },
        new ColumnDefinition(1, GridUnitType.Star),
    ];

    private Control Row(PropertyItem item)
    {
        var grid = new Grid
        {
            Margin = new Thickness(0, 3),
            DataContext = item,
            ColumnDefinitions = LabelColumns(),
        };
        if (item.Description.Length > 0) ToolTip.SetTip(grid, item.Description);
        grid.Children.Add(new TextBlock
        {
            Text = item.DisplayName,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 16, 0),
        });

        Control editor;
        if (item.IsBool)
        {
            var check = new CheckBox { VerticalAlignment = VerticalAlignment.Center };
            check.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(PropertyItem.BoolValue)) { Mode = BindingMode.TwoWay });
            editor = check;
        }
        else if (item.IsEnum)
        {
            var combo = new ComboBox { ItemsSource = item.EnumValues, MinHeight = 32, HorizontalAlignment = HorizontalAlignment.Stretch };
            combo.Bind(SelectingItemsControl.SelectedItemProperty, new Binding(nameof(PropertyItem.Value)) { Mode = BindingMode.TwoWay });
            editor = combo;
        }
        else
        {
            var box = new TextBox
            {
                MinHeight = item.IsMultiline ? 160 : 32,
                MaxHeight = item.IsMultiline ? 420 : double.PositiveInfinity,
                AcceptsReturn = item.IsMultiline,
                VerticalContentAlignment = item.IsMultiline ? VerticalAlignment.Top : VerticalAlignment.Center,
            };
            if (item.IsMultiline && this.TryFindResource("MonoFont", out var mono) && mono is FontFamily family) box.FontFamily = family;
            // Text and whole numbers round-trip exactly, so they apply while typing (things that show them update live);
            // decimals wait for focus to leave so "1." isn't reformatted under the caret.
            var trigger = item.AppliesWhileTyping ? UpdateSourceTrigger.PropertyChanged : UpdateSourceTrigger.LostFocus;
            box.Bind(TextBox.TextProperty, new Binding(nameof(PropertyItem.Text)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = trigger });
            editor = box;
        }
        Grid.SetColumn(editor, 1);
        grid.Children.Add(editor);
        return grid;
    }
}
