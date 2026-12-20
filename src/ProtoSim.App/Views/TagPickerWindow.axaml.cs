using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ProtoSim.App.Platform;

namespace ProtoSim.App.Views;

/// <summary>A filterable list of project tags ("Device/Tag"); double-click or Enter chooses one.</summary>
public partial class TagPickerWindow : Window
{
    private IReadOnlyList<string> _all = [];
    private string _noun = "tags";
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
        TagList.AddHandler(PointerPressedEvent, OnChoicePressed, RoutingStrategies.Tunnel);
        Opened += (_, _) => FilterBox.Focus();
    }

    public string? Chosen { get; private set; }

    /// <summary>The tag last clicked in Assign tags: Shift+click sets every tag from it to the one clicked.</summary>
    private TagChoice? _anchor;

    /// <summary>
    /// Assign tags: Shift+click checks (or unchecks, like the tag last clicked) every shown tag between the tag last
    /// clicked and this one. A plain click or Ctrl+click checks or unchecks one tag. The web UI's pickTags matches it.
    /// </summary>
    private void OnChoicePressed(object? sender, PointerPressedEventArgs e)
    {
        if (_choices == null || (e.Source as Control)?.DataContext is not TagChoice choice || !e.GetCurrentPoint(TagList).Properties.IsLeftButtonPressed) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _anchor != null && TagList.ItemsSource is List<TagChoice> shown)
        {
            int from = shown.IndexOf(_anchor), to = shown.IndexOf(choice);
            if (from >= 0 && to >= 0)
            {
                bool value = _anchor.IsChecked;
                for (int i = Math.Min(from, to); i <= Math.Max(from, to); i++) shown[i].IsChecked = value;
                e.Handled = true;
                return;
            }
        }
        _anchor = choice;
    }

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
        CountText.Text = $"{items.Count} of {_all.Count} {_noun}";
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

    /// <summary>
    /// Shows the list with <paramref name="current"/> selected; returns the chosen tag, or null when cancelled. Also
    /// picks an equipment node (Add to node…), with <paramref name="noun"/> and <paramref name="placeholder"/> for nodes.
    /// </summary>
    public static string? Pick(string title, IReadOnlyList<string> references, string current, string noun = "tags", string? placeholder = null)
    {
        var w = new TagPickerWindow { Title = title, _noun = noun };
        w.Heading.Text = title;
        if (placeholder != null) w.FilterBox.PlaceholderText = placeholder;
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
        w.HintText.IsVisible = true;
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
