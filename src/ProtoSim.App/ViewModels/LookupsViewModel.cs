using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using ProtoSim.App.Mvvm;
using ProtoSim.App.Platform;
using ProtoSim.App.Views;
using ProtoSim.Core;
using ProtoSim.Core.Lookups;

namespace ProtoSim.App.ViewModels;

/// <summary>
/// The Lookup Tables page: fixed lists of values for the String tags whose names match a pattern. The web UI's lookups.js
/// works the same way.
/// </summary>
public sealed class LookupsViewModel : ObservableObject
{
    private readonly Func<IEnumerable<DeviceViewModel>> _devices;
    private LookupTableViewModel? _selectedTable;
    private LookupValueViewModel? _selectedValue;
    private LookupSet? _set;
    private int _ticks;

    public LookupsViewModel(Func<IEnumerable<DeviceViewModel>> devices)
    {
        _devices = devices;
        AddTableCommand = new RelayCommand(AddTable);
        RemoveTableCommand = new RelayCommand(RemoveTable, () => SelectedTable != null);
        ImportCommand = new RelayCommand(Import);
        ExportCommand = new RelayCommand(p => Export(p as string == "json"), _ => Tables.Count > 0);
        RemoveValueCommand = new RelayCommand(RemoveValue, () => SelectedTable != null && SelectedValue != null);
        EditValuesCommand = new RelayCommand(EditValues, () => SelectedTable != null);
    }

    public ObservableCollection<LookupTableViewModel> Tables { get; } = [];
    public ICommand AddTableCommand { get; }
    public ICommand RemoveTableCommand { get; }
    public ICommand ImportCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand RemoveValueCommand { get; }
    public ICommand EditValuesCommand { get; }
    public bool HasNoTables => Tables.Count == 0;
    public bool HasTable => SelectedTable != null;

    public LookupTableViewModel? SelectedTable
    {
        get => _selectedTable;
        set
        {
            // The grid clears its selection when the page is shown again; a table stays selected, as in the web UI (LookupsView selects its row).
            if (value == null && _selectedTable != null && Tables.Contains(_selectedTable)) return;
            if (!SetProperty(ref _selectedTable, value)) return;
            SelectedValue = null;
            OnPropertyChanged(nameof(HasTable));
        }
    }

    public LookupValueViewModel? SelectedValue { get => _selectedValue; set => SetProperty(ref _selectedValue, value); }

    public void Load(IEnumerable<LookupTable> tables)
    {
        var selected = SelectedTable?.Id;
        Tables.Clear();
        foreach (var t in tables) Tables.Add(new LookupTableViewModel(t, this));
        SelectedTable = Tables.FirstOrDefault(t => t.Id == selected) ?? Tables.FirstOrDefault();
        OnChanged();
    }

    public void Clear() => Load([]);

    public List<LookupTable> ToModels() => Tables.Select(t => t.ToModel()).ToList();

    /// <summary>Called after every edit: the tables are matched to the tags again at the next refresh.</summary>
    internal void OnChanged()
    {
        _set = null;
        _ticks = 0;
        OnPropertyChanged(nameof(HasNoTables));
    }

    /// <summary>Puts the tables' values into the tags. While connected to a server, the server writes them and this only marks the tags.</summary>
    public void Apply(bool writeValues)
    {
        _set ??= new LookupSet(ToModels());
        foreach (var d in _devices()) _set.Apply(d.Tags.Select(t => t.Tag), writeValues);
    }

    /// <summary>Four times a second: applies the tables and, while the page is shown, updates its lists of matching tags.</summary>
    public void Refresh(bool isShown, bool writeValues)
    {
        Apply(writeValues);
        if (!isShown || _ticks++ % 4 != 0) return;
        var matches = Tables.ToDictionary(t => t.Id, _ => new List<LookupMatchRow>());
        foreach (var d in _devices())
            foreach (var (tag, match) in _set!.Match(d.Tags.Select(t => t.Tag)))
                if (match != null && matches.TryGetValue(match.Table.Id, out var rows))
                    rows.Add(new($"{d.Name}/{tag.Name}", match.Problem(tag) is { } problem ? string.Empty : match.Value!, match.Problem(tag) ?? string.Empty));
        foreach (var t in Tables) t.SetMatches(matches[t.Id]);
    }

    public bool IsNameFree(string name, LookupTableViewModel? except) =>
        name.Length > 0 && !Tables.Any(t => !ReferenceEquals(t, except) && t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private void AddTable()
    {
        int n = 1;
        while (!IsNameFree($"Lookup {n}", null)) n++;
        var table = new LookupTableViewModel(new LookupTable { Name = $"Lookup {n}", FirstNumber = LookupTable.DefaultFirstNumber }, this);
        Tables.Add(table);
        SelectedTable = table;
        OnChanged();
    }

    private void RemoveTable()
    {
        if (SelectedTable is not { } table) return;
        if (MessageDialog.Show($"Remove the lookup table '{table.Name}'? Its tags keep their values and can be changed again.", "Remove Lookup Table?",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        int index = Tables.IndexOf(table);
        Tables.Remove(table);
        SelectedTable = Tables.Count > 0 ? Tables[Math.Min(index, Tables.Count - 1)] : null;
        OnChanged();
    }

    // ---- Values ----

    /// <summary>Adds an empty value at the end and returns its row, which the view opens for editing.</summary>
    public LookupValueViewModel? AddValue()
    {
        if (SelectedTable is not { } table) return null;
        table.SetValues(table.Values.Select(v => v.Value).Append(string.Empty));
        return SelectedValue = table.Values[^1];
    }

    private void RemoveValue()
    {
        if (SelectedTable is not { } table || SelectedValue is not { } value) return;
        int index = table.Values.IndexOf(value);
        table.SetValues(table.Values.Where(v => !ReferenceEquals(v, value)).Select(v => v.Value));
        SelectedValue = table.Values.Count > 0 ? table.Values[Math.Min(index, table.Values.Count - 1)] : null;
    }

    private void EditValues()
    {
        if (SelectedTable is not { } table) return;
        var text = TextPromptDialog.AskLines("Edit Values", table.Numbered ? $"One value per line. The first line is number {table.FirstNumber}." : "One value per line, in the order the tags take them.", string.Join('\n', table.Values.Select(v => v.Value)));
        if (text == null) return;
        text = text.ReplaceLineEndings("\n").TrimEnd();
        table.SetValues(text.Length == 0 ? [] : text.Split('\n').Select(v => v.Trim()));
    }

    // ---- Files ----

    private void Export(bool json)
    {
        var dlg = json
            ? new SaveFileDialog { Title = "Export Lookup Tables as JSON", Filter = "JSON (*.json)|*.json", FileName = "lookup-tables.json" }
            : new SaveFileDialog { Title = "Export Lookup Tables as CSV", Filter = "CSV (*.csv)|*.csv", FileName = "lookup-tables.csv" };
        if (dlg.ShowDialog() != true) return;
        try { File.WriteAllText(dlg.FileName, LookupFiles.Write(ToModels(), json)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageDialog.Show(ex.Message, "Export Lookup Tables", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void Import()
    {
        var dlg = new OpenFileDialog { Title = "Import Lookup Tables", Filter = "CSV or JSON (*.csv, *.json)|*.csv;*.json|CSV (*.csv)|*.csv|JSON (*.json)|*.json|All files (*.*)|*.*" };
        if (dlg.ShowDialog() != true) return;
        try { MessageDialog.Show(ImportText(File.ReadAllText(dlg.FileName)), "Import Lookup Tables"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageDialog.Show(ex.Message, "Import Lookup Tables", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Imports a file's text and returns what to tell the user.</summary>
    public string ImportText(string text)
    {
        var imported = LookupFiles.Read(text);
        var models = ToModels();
        var result = LookupFiles.Merge(models, imported);
        Load(models);
        SelectedTable = Tables.First(t => t.Name.Equals(imported[0].Name, StringComparison.OrdinalIgnoreCase));
        return $"Added {Count(result.Added)} and replaced {Count(result.Replaced)}.";
    }

    private static string Count(int n) => n == 1 ? "1 lookup table" : $"{n} lookup tables";
}

/// <summary>A tag whose name matches a lookup table, with its value or why it gets none.</summary>
public sealed record LookupMatchRow(string Tag, string Value, string Status);

public sealed class LookupTableViewModel : ObservableObject
{
    private readonly LookupsViewModel _owner;
    private string _name;
    private string? _nameError;
    private string _patternsText;
    private bool _numbered;
    private int _firstNumber;
    private IReadOnlyList<LookupMatchRow> _matches = [];

    public LookupTableViewModel(LookupTable model, LookupsViewModel owner)
    {
        _owner = owner;
        Id = model.Id;
        _name = model.Name;
        _patternsText = string.Join('\n', model.Patterns);
        _numbered = model.Numbered;
        _firstNumber = model.FirstNumber;
        foreach (var v in model.Values) Values.Add(new LookupValueViewModel(FirstRow + Values.Count, v, owner));
    }

    public string Id { get; }

    /// <summary>The table's name; an empty name, or one another table has, is refused.</summary>
    public string Name
    {
        get => _name;
        set
        {
            value = (value ?? string.Empty).Trim();
            bool free = _owner.IsNameFree(value, this);
            NameError = free ? null : $"'{value}' is empty or already used.";
            if (free && SetProperty(ref _name, value)) _owner.OnChanged();
            else OnPropertyChanged();
        }
    }

    public string? NameError { get => _nameError; private set => SetProperty(ref _nameError, value); }

    /// <summary>The tag patterns, one per line.</summary>
    public string PatternsText
    {
        get => _patternsText;
        set
        {
            if (!SetProperty(ref _patternsText, value ?? string.Empty)) return;
            OnPropertyChanged(nameof(PatternSummary));
            _owner.OnChanged();
        }
    }

    /// <summary>Whether the number in a tag's name picks its value; otherwise the tags take the values in order.</summary>
    public bool Numbered
    {
        get => _numbered;
        set
        {
            if (!SetProperty(ref _numbered, value)) return;
            OnPropertyChanged(nameof(NumberingHint));
            Renumber();
        }
    }

    public int FirstNumber => _firstNumber;

    /// <summary>The number that picks the first value, as typed; anything but a whole number is refused.</summary>
    public string FirstNumberText
    {
        get => _firstNumber.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (int.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n <= LookupFiles.MaxNumber && n != _firstNumber)
            {
                _firstNumber = n;
                Renumber();
            }
            OnPropertyChanged();
        }
    }

    public string NumberingHint => Numbered
        ? "The last x or # is the number that picks the value. A name without a number gets the first value."
        : "The matching String tags of each endpoint take the values in the order they are listed.";

    private int FirstRow => LookupFiles.FirstRow(new LookupTable { Numbered = _numbered, FirstNumber = _firstNumber });

    private void Renumber()
    {
        for (int i = 0; i < Values.Count; i++) Values[i].Number = FirstRow + i;
        _owner.OnChanged();
    }

    private List<string> Patterns => _patternsText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    public string PatternSummary => string.Join(", ", Patterns);
    public ObservableCollection<LookupValueViewModel> Values { get; } = [];
    public int ValueCount => Values.Count;

    public IReadOnlyList<LookupMatchRow> Matches { get => _matches; private set => SetProperty(ref _matches, value); }

    /// <summary>How many tags get their value from the table.</summary>
    public int TagCount => _matches.Count(m => m.Status.Length == 0);

    internal void SetMatches(List<LookupMatchRow> matches)
    {
        if (matches.SequenceEqual(_matches)) return; // keeps the grid's scroll position
        Matches = matches;
        OnPropertyChanged(nameof(TagCount));
    }

    public void SetValues(IEnumerable<string> values)
    {
        var list = values.ToList();
        Values.Clear();
        foreach (var v in list) Values.Add(new LookupValueViewModel(FirstRow + Values.Count, v, _owner));
        OnPropertyChanged(nameof(ValueCount));
        _owner.OnChanged();
    }

    public LookupTable ToModel() => new() { Id = Id, Name = Name, Patterns = Patterns, Numbered = Numbered, FirstNumber = FirstNumber, Values = Values.Select(v => v.Value).ToList() };
}

public sealed class LookupValueViewModel(int number, string value, LookupsViewModel owner) : ObservableObject
{
    private int _number = number;
    private string _value = value;

    public int Number { get => _number; set => SetProperty(ref _number, value); }
    public string Value { get => _value; set { if (SetProperty(ref _value, value ?? string.Empty)) owner.OnChanged(); } }
}
