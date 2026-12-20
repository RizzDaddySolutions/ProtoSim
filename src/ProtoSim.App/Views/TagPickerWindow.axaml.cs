using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ProtoSim.App.Platform;

namespace ProtoSim.App.Views;

/// <summary>A filterable list of project tags ("Device/Tag"); double-click or Enter chooses one.</summary>
public partial class TagPickerWindow : Window
{
    private IReadOnlyList<string> _all = [];
    private List<TagChoice>? _choices;

    public TagPickerWindow()
    {
        InitializeComponent();
        OkButton.Click += (_, _) => Choose();
        CancelButton.Click += (_, _) => Close(false);
        FilterBox.TextChanged += (_, _) => ApplyFilter();
        TagList.DoubleTapped += (_, _) => { if (_choices == null) Choose(); };
        TagList.SelectionChanged += (_, _) => { if (_choices == null) OkButton.IsEnabled = TagList.SelectedItem != null; };
        // Arrow keys in the filter box move through the list, so the mouse isn't needed.
        FilterBox.AddHandler(KeyDownEvent, OnFilterKeyDown, RoutingStrategies.Tunnel);
        Opened += (_, _) => FilterBox.Focus();
    }

    public string? Chosen { get; private set; }

    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        int count = TagList.ItemCount;
        if (count == 0) return;
        if (e.Key == Key.Down) { TagList.SelectedIndex = Math.Min(count - 1, TagList.SelectedIndex + 1); TagList.ScrollIntoView(TagList.SelectedIndex); e.Handled = true; }
        else if (e.Key == Key.Up) { TagList.SelectedIndex = Math.Max(0, TagList.SelectedIndex - 1); TagList.ScrollIntoView(TagList.SelectedIndex); e.Handled = true; }
    }

    private void ApplyFilter()
    {
        var words = (FilterBox.Text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (_choices != null)
        {
            TagList.ItemsSource = _choices.Where(c => words.All(w => c.Reference.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
            UpdateCount();
            return;
        }
        var selected = TagList.SelectedItem as string;
        var items = _all.Where(r => words.All(w => r.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        TagList.ItemsSource = items;
        TagList.SelectedItem = selected != null && items.Contains(selected) ? selected : items.FirstOrDefault();
        CountText.Text = $"{items.Count} of {_all.Count} tags";
    }

    private void UpdateCount()
    {
        if (_choices == null) return;
        int selected = _choices.Count(c => c.IsChecked);
        CountText.Text = $"{selected} selected · {TagList.ItemCount} of {_all.Count} tags";
        OkButton.IsEnabled = selected > 0;
    }

    private void Choose()
    {
        if (_choices != null)
        {
            Close(true);
            return;
        }
        if (TagList.SelectedItem is not string tag) return;
        Chosen = tag;
        Close(true);
    }

    /// <summary>Shows the list with <paramref name="current"/> selected; returns the chosen tag, or null when cancelled.</summary>
    public static string? Pick(string title, IReadOnlyList<string> references, string current)
    {
        var w = new TagPickerWindow { Title = title };
        w.Heading.Text = title;
        w._all = references;
        w.ApplyFilter();
        var match = references.FirstOrDefault(r => string.Equals(r, current, StringComparison.OrdinalIgnoreCase))
                    ?? references.FirstOrDefault(r => current.Length > 0 && r.EndsWith("/" + current, StringComparison.OrdinalIgnoreCase));
        if (match != null)
        {
            w.TagList.SelectedItem = match;
            w.TagList.ScrollIntoView(match);
        }
        return Modal.ShowDialog(w) ? w.Chosen : null;
    }

    /// <summary>
    /// Shows the tags with a check box each; returns the checked tags, or none when
    /// cancelled. Used to assign tags to an equipment node.
    /// </summary>
    public static IReadOnlyList<string> PickMany(string title, IReadOnlyList<string> references)
    {
        var w = new TagPickerWindow { Title = title };
        w.Heading.Text = title;
        w.OkButton.Content = "Assign";
        w.TagList.Classes.Add("many");
        w._all = references;
        w._choices = references.Select(r => new TagChoice(r)).ToList();
        foreach (var c in w._choices) c.Changed = w.UpdateCount;
        w.ApplyFilter();
        return Modal.ShowDialog(w) ? w._choices.Where(c => c.IsChecked).Select(c => c.Reference).ToList() : [];
    }
}

/// <summary>A row of <see cref="TagPickerWindow.PickMany"/>.</summary>
public sealed class TagChoice(string reference) : ProtoSim.Core.ObservableObject
{
    private bool _isChecked;
    public string Reference { get; } = reference;
    public Action? Changed { get; set; }
    public bool IsChecked { get => _isChecked; set { if (SetProperty(ref _isChecked, value)) Changed?.Invoke(); } }
}
