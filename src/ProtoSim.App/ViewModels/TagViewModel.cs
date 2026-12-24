using System.ComponentModel;
using ProtoSim.Core;
using ProtoSim.Core.Data;
using ProtoSim.Core.Simulation;

namespace ProtoSim.App.ViewModels;

public static class EnumLists
{
    public static TagDataType[] DataTypes { get; } = Enum.GetValues<TagDataType>();
    public static WordOrder[] WordOrders { get; } = Enum.GetValues<WordOrder>();
    public static SimulationKind[] SimulationKinds { get; } = Enum.GetValues<SimulationKind>();
}

/// <summary>Grid row for a tag: keeps the binding in sync with address/type edits and shows the live value.</summary>
public sealed class TagViewModel : ObservableObject, IEditableRow
{
    private readonly IDeviceDataModel _model;
    private string _valueText = string.Empty;
    private string? _error;

    public TagViewModel(SimTag tag, IDeviceDataModel model)
    {
        Tag = tag;
        _model = model;
        Tag.PropertyChanged += OnTagChanged;
        _simulation = tag.Simulation;
        _simulation.PropertyChanged += OnSimulationChanged;
        Rebind();
    }

    private SimulationSettings _simulation;

    /// <summary>Whether the internal simulator can drive this row: not a String tag and not bound to a remote tag.</summary>
    public bool CanSimulate => Tag.SupportsSimulation && !Tag.IsClientBound;

    // Which simulation parameters apply to this row's simulation kind (others are greyed out).
    public bool UsesRange => CanSimulate && SimulationSettings.UsesRange(Tag.Simulation.Kind);
    public bool UsesPeriod => CanSimulate && SimulationSettings.UsesPeriod(Tag.Simulation.Kind);
    public bool UsesStep => CanSimulate && SimulationSettings.UsesStep(Tag.Simulation.Kind);
    public bool UsesInterval => CanSimulate && SimulationSettings.UsesInterval(Tag.Simulation.Kind);
    public bool CanConfigureSimulation => CanSimulate && !Tag.Writable;
    public bool CanEditValue => Tag.CanEditValue;

    /// <summary>Tooltip of the value: which lookup table sets it, or null.</summary>
    public string? LookupHint => Tag.Lookup == null ? null : Tag.ReadOnlyReason;
    private IReadOnlyList<ClientSourceOption> _sourceOptions = [];
    public IReadOnlyList<ClientSourceOption> SourceOptions => _sourceOptions;
    public ClientSourceOption? SelectedSource
    {
        get => _sourceOptions.FirstOrDefault(s => s.ClientId == Tag.ClientId && s.TagId == Tag.ClientTagId);
        set
        {
            if (value == null) return;
            Tag.ClientId = value.ClientId;
            Tag.ClientTagId = value.TagId;
            Error = null;
            OnPropertyChanged();
        }
    }
    public void SetSourceOptions(IReadOnlyList<ClientSourceOption> options)
    {
        if (ReferenceEquals(_sourceOptions, options)) return;
        _sourceOptions = options;
        OnPropertyChanged(nameof(SourceOptions));
        OnPropertyChanged(nameof(SelectedSource));
    }

    private void OnSimulationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SimulationSettings.Kind) or null) RaiseSimulationShape();
        if (e.PropertyName is nameof(SimulationSettings.Enabled) or null) GridMetadataChanged?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? GridMetadataChanged;

    private void RaiseSimulationShape()
    {
        OnPropertyChanged(nameof(UsesRange));
        OnPropertyChanged(nameof(UsesPeriod));
        OnPropertyChanged(nameof(UsesStep));
        OnPropertyChanged(nameof(UsesInterval));
    }

    public SimTag Tag { get; }
    public bool IsEditing { get; set; }

    /// <summary>Set while connected to a server: a value typed into the grid is also written there.</summary>
    public Action<string>? RemoteWrite { get; set; }

    public string? Error { get => _error ?? Tag.SourceError; private set { if (SetProperty(ref _error, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => Error != null;
    public static string[] BooleanValues { get; } = ["false", "true"];
    public bool IsBoolean => Tag.DataType == TagDataType.Bool;

    public string BooleanValue
    {
        get => ValueText.Equals("true", StringComparison.OrdinalIgnoreCase) || ValueText == "1" ? "true" : "false";
        set => ValueText = value;
    }

    public string ValueText
    {
        get => _valueText;
        set => WriteValue(value, userEdit: true);
    }

    public void RestoreValue(string value) => WriteValue(value, userEdit: false);

    private void WriteValue(string value, bool userEdit)
    {
        var binding = Tag.Binding;
        if (binding == null) return;
        if (userEdit && !CanEditValue) { Error = Tag.ReadOnlyReason; return; }
        try
        {
            binding.Write(value);
            Error = null;
            if (userEdit) RemoteWrite?.Invoke(value);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            Error = ex.Message;
        }
        Refresh();
    }

    private void OnTagChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SimTag.Address) or nameof(SimTag.DataType) or nameof(SimTag.WordOrder))
            Rebind();
        if (e.PropertyName == nameof(SimTag.DataType))
        {
            OnPropertyChanged(nameof(IsBoolean));
            OnPropertyChanged(nameof(CanSimulate));
            OnPropertyChanged(nameof(CanConfigureSimulation));
            RaiseSimulationShape();
        }
        if (e.PropertyName == nameof(SimTag.Lookup))
        {
            OnPropertyChanged(nameof(CanEditValue));
            OnPropertyChanged(nameof(LookupHint));
        }
        if (e.PropertyName is nameof(SimTag.ClientId) or nameof(SimTag.ClientTagId) or nameof(SimTag.SourceWritable) or nameof(SimTag.SourceError) or nameof(SimTag.Writable))
        {
            OnPropertyChanged(nameof(CanEditValue));
            OnPropertyChanged(nameof(CanSimulate));
            OnPropertyChanged(nameof(CanConfigureSimulation));
            OnPropertyChanged(nameof(Error));
            OnPropertyChanged(nameof(HasError));
            OnPropertyChanged(nameof(SelectedSource));
            RaiseSimulationShape();
        }
        if (e.PropertyName == nameof(SimTag.Simulation) && !ReferenceEquals(_simulation, Tag.Simulation))
        {
            _simulation.PropertyChanged -= OnSimulationChanged;
            _simulation = Tag.Simulation;
            _simulation.PropertyChanged += OnSimulationChanged;
            RaiseSimulationShape();
        }
        if (e.PropertyName is nameof(SimTag.Name) or nameof(SimTag.Address) or nameof(SimTag.DataType) or nameof(SimTag.Description)
            or nameof(SimTag.Writable) or nameof(SimTag.Simulation) or nameof(SimTag.ClientId) or nameof(SimTag.ClientTagId) or null)
            GridMetadataChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Rebind()
    {
        var old = Tag.Binding;
        Tag.Binding = null;
        old?.Dispose();
        try
        {
            Tag.Binding = _model.Bind(Tag.Address, Tag.DataType, Tag.WordOrder);
            Error = null;
        }
        catch (Exception ex)
        {
            Tag.Binding = null;
            Error = ex.Message;
        }
        Refresh();
    }

    public void Refresh()
    {
        if (IsEditing) return;
        var b = Tag.Binding;
        string text;
        try { text = b == null ? "—" : ValueConverter.Format(b.Read()); }
        catch (Exception ex) { text = "—"; Error = ex.Message; }
        if (text != _valueText)
        {
            _valueText = text;
            OnPropertyChanged(nameof(ValueText));
            OnPropertyChanged(nameof(BooleanValue));
        }
    }

    /// <summary>Stops tracking the tag and releases its binding (removes the node for node-based protocols).</summary>
    public void Detach()
    {
        Tag.PropertyChanged -= OnTagChanged;
        _simulation.PropertyChanged -= OnSimulationChanged;
        var b = Tag.Binding;
        Tag.Binding = null;
        b?.Dispose();
    }
}
