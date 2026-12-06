using System.Globalization;
using ProtoSim.Remote.Contracts;

namespace ProtoSim.Remote.ViewModels;

public static class Choices
{
    public static string[] DataTypes { get; } = ["Bool", "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64", "Float32", "Float64", "String"];
    public static string[] WordOrders { get; } = ["ABCD", "CDAB", "BADC", "DCBA"];
    public static string[] SimulationKinds { get; } = ["None", "Ramp", "Sine", "Triangle", "Square", "Random", "RandomWalk", "Counter", "Toggle"];
}

/// <summary>A device in the left list; refreshed in place from the server.</summary>
public sealed class DeviceItem(DeviceDto dto) : ObservableObject
{
    private DeviceDto _dto = dto;

    public DeviceDto Dto { get => _dto; set { _dto = value; OnPropertyChanged(string.Empty); } }
    public string Name => _dto.Name;
    public string Protocol => _dto.Protocol;
    public string Endpoint => _dto.Endpoint;
    public string State => _dto.State;
    public bool IsRunning => _dto.State == "Running";
    public string Summary => _dto.State == "Faulted"
        ? $"Faulted: {_dto.LastError}"
        : $"{_dto.Protocol} · {_dto.Endpoint} · {_dto.TagCount} tags" + (IsRunning ? $" · {_dto.ActiveConnections} conn · {_dto.RequestsPerSecond:0.#} req/s" : "");
}

/// <summary>
/// A row of the tag grid. Definition edits mark the row changed until "Apply" sends them; a value edit is written at once.
/// </summary>
public sealed class TagRow : ObservableObject
{
    private readonly Func<TagRow, string, Task> _writeValue;
    private string _name, _address, _dataType, _wordOrder, _description, _simKind;
    private bool _writable, _simEnabled;
    private double _min, _max, _period, _step;
    private int _interval;
    private string _value = string.Empty;
    private string? _error;
    private bool _isDirty;
    private bool _loading;

    public TagRow(TagDto dto, Func<TagRow, string, Task> writeValue)
    {
        _writeValue = writeValue;
        OriginalName = dto.Name;
        _name = _address = _dataType = _wordOrder = _description = _simKind = string.Empty;
        Load(dto, force: true);
    }

    /// <summary>The name the server knows the tag by (until a rename is applied).</summary>
    public string OriginalName { get; private set; }

    /// <summary>True while the user edits a cell of this row; refreshes leave the row alone meanwhile.</summary>
    public bool IsEditing { get; set; }

    public bool IsDirty { get => _isDirty; private set { if (SetProperty(ref _isDirty, value)) OnPropertyChanged(nameof(Marker)); } }
    public string Marker => _isDirty ? "●" : string.Empty;

    private void Edit<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(name);
        if (!_loading) IsDirty = true;
    }

    public string Name { get => _name; set => Edit(ref _name, value?.Trim() ?? string.Empty, nameof(Name)); }
    public string Address { get => _address; set => Edit(ref _address, value?.Trim() ?? string.Empty, nameof(Address)); }
    public string DataType { get => _dataType; set => Edit(ref _dataType, value ?? "UInt16", nameof(DataType)); }
    public string WordOrder { get => _wordOrder; set => Edit(ref _wordOrder, value ?? "ABCD", nameof(WordOrder)); }
    public string Description { get => _description; set => Edit(ref _description, value ?? string.Empty, nameof(Description)); }
    public bool Writable { get => _writable; set { Edit(ref _writable, value, nameof(Writable)); if (value && !_loading) SimKind = "None"; } }
    public bool SimEnabled { get => _simEnabled; set => Edit(ref _simEnabled, value, nameof(SimEnabled)); }
    public string SimKind { get => _simKind; set => Edit(ref _simKind, value ?? "None", nameof(SimKind)); }
    public double Min { get => _min; set => Edit(ref _min, value, nameof(Min)); }
    public double Max { get => _max; set => Edit(ref _max, value, nameof(Max)); }
    public double PeriodSeconds { get => _period; set => Edit(ref _period, value, nameof(PeriodSeconds)); }
    public double Step { get => _step; set => Edit(ref _step, value, nameof(Step)); }
    public int IntervalMs { get => _interval; set => Edit(ref _interval, value, nameof(IntervalMs)); }

    /// <summary>Live value; typing a new one writes it to the server.</summary>
    public string Value
    {
        get => _value;
        set
        {
            value ??= string.Empty;
            if (_loading) { SetProperty(ref _value, value); return; }
            if (value == _value) return;
            _ = _writeValue(this, value);
        }
    }

    public string? Error { get => _error; set => SetProperty(ref _error, value); }

    /// <summary>Takes the server's copy. Unapplied edits are kept unless <paramref name="force"/>; the value always updates.</summary>
    public void Load(TagDto dto, bool force = false)
    {
        _loading = true;
        try
        {
            if (!IsEditing) Value = dto.Value ?? "—";
            Error = dto.Error;
            if (!force && (IsDirty || IsEditing)) return;
            OriginalName = dto.Name;
            Name = dto.Name;
            Address = dto.Address;
            DataType = dto.DataType;
            WordOrder = dto.WordOrder;
            Description = dto.Description;
            Writable = dto.Writable;
            SimEnabled = dto.Simulation.Enabled;
            SimKind = dto.Simulation.Kind;
            Min = dto.Simulation.Min;
            Max = dto.Simulation.Max;
            PeriodSeconds = dto.Simulation.PeriodSeconds;
            Step = dto.Simulation.Step;
            IntervalMs = dto.Simulation.IntervalMs;
            IsDirty = false;
        }
        finally { _loading = false; }
    }

    public TagDto ToDto() => new()
    {
        Name = Name,
        Address = Address,
        DataType = DataType,
        WordOrder = WordOrder,
        Description = Description,
        Writable = Writable,
        Simulation = new SimulationDto { Enabled = SimEnabled, Kind = SimKind, Min = Min, Max = Max, PeriodSeconds = PeriodSeconds, Step = Step, IntervalMs = IntervalMs },
    };
}

public sealed class LogLine(LogEntryDto e)
{
    public string Time { get; } = e.Timestamp.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
    public string Direction { get; } = e.Direction;
    public string Remote { get; } = e.Remote;
    public string Summary { get; } = e.Summary;
}
