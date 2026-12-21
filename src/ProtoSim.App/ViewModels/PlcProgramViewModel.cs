using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using ProtoSim.App.Mvvm;
using ProtoSim.App.Platform;
using ProtoSim.App.Services;
using ProtoSim.App.Views;
using ProtoSim.Core;
using ProtoSim.Core.Protocols;
using ProtoSim.Remote.Contracts;

namespace ProtoSim.App.ViewModels;

/// <summary>
/// Program tab, for devices that run an imported PLC program (<see cref="IPlcProgramHost"/>, e.g. the Modicon M580).
/// The web UI's twin is programTab in Web/device.js: keep wording, order and behaviour the same.
/// </summary>
public sealed class PlcProgramViewModel : ObservableObject
{
    public const string NoProgramText = "No program yet. Import a Control Expert export (.XEF or .ZEF): in Control Expert, choose File > Export project.";
    public const string NoSectionText = "Select a section to see its source.";

    private readonly IPlcProgramHost _host;
    private readonly DeviceViewModel _device;
    private PlcStatusDto? _remote;
    private PlcRunState _state = PlcRunState.NoProgram;
    private long _sectionsVersion = -1;
    private string _stateText = "No Program";
    private string _cycles = "0";
    private string _lastScan = "0.00";
    private string _maxScan = "0.00";
    private string _period = "0";
    private string _variables = "0";
    private string _info = NoProgramText;
    private string? _error;
    private string _warnings = string.Empty;
    private int _warningCount;
    private PlcSectionInfo? _selectedSection;
    private string _sourceText = NoSectionText;

    public PlcProgramViewModel(IPlcProgramHost host, DeviceViewModel device)
    {
        _host = host;
        _device = device;
        ImportCommand = new AsyncRelayCommand(ImportAsync, () => !_device.IsImporting);
        RunCommand = new RelayCommand(() => Command("run", _host.Run), () => _state is PlcRunState.Stopped or PlcRunState.Halted);
        StopCommand = new RelayCommand(() => Command("stop", _host.Stop), () => _state == PlcRunState.Running);
        ColdStartCommand = new RelayCommand(ColdStart, () => _state is PlcRunState.Running or PlcRunState.Stopped or PlcRunState.Halted);
        Refresh();
    }

    public ICommand ImportCommand { get; }
    public ICommand RunCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand ColdStartCommand { get; }

    public string FileFilter
    {
        get
        {
            var patterns = string.Join(";", _host.ProgramFileTypes.Select(t => "*" + t));
            return $"{_host.ProgramFileDescription} ({patterns})|{patterns}|All files (*.*)|*.*";
        }
    }

    public string StateText { get => _stateText; private set => SetProperty(ref _stateText, value); }
    public string Cycles { get => _cycles; private set => SetProperty(ref _cycles, value); }
    public string LastScan { get => _lastScan; private set => SetProperty(ref _lastScan, value); }
    public string MaxScan { get => _maxScan; private set => SetProperty(ref _maxScan, value); }
    public string Period { get => _period; private set => SetProperty(ref _period, value); }
    public string Variables { get => _variables; private set => SetProperty(ref _variables, value); }
    public string Info { get => _info; private set => SetProperty(ref _info, value); }
    public string? Error { get => _error; private set => SetProperty(ref _error, value); }
    public string Warnings { get => _warnings; private set => SetProperty(ref _warnings, value); }
    public bool HasWarnings => _warningCount > 0;
    public string WarningsHeader => $"WARNINGS ({_warningCount})";

    public ObservableCollection<PlcSectionInfo> Sections { get; } = [];

    public PlcSectionInfo? SelectedSection
    {
        get => _selectedSection;
        set
        {
            if (!SetProperty(ref _selectedSection, value)) return;
            SourceText = value == null ? NoSectionText : _host.GetSectionSource(value.Name) ?? string.Empty;
        }
    }

    public string SourceText { get => _sourceText; private set => SetProperty(ref _sourceText, value); }

    /// <summary>Status of the same device on the server while connected to one (the local copy doesn't run).</summary>
    public void ApplyRemote(PlcStatusDto? status)
    {
        _remote = status;
        Refresh();
    }

    public void ClearRemote() => ApplyRemote(null);

    /// <summary>Called by the UI timer while the device is selected.</summary>
    public void Refresh()
    {
        var s = _remote is { } r ? FromDto(r) : _host.GetStatus();
        var old = _state;
        _state = s.State;
        StateText = Describe(s.State);
        Cycles = s.Cycles.ToString("N0", CultureInfo.CurrentCulture);
        LastScan = s.LastScanMs.ToString("0.00", CultureInfo.CurrentCulture);
        MaxScan = s.MaxScanMs.ToString("0.00", CultureInfo.CurrentCulture);
        Period = s.PeriodMs.ToString(CultureInfo.CurrentCulture);
        Variables = s.VariableCount.ToString("N0", CultureInfo.CurrentCulture);
        Info = s.State == PlcRunState.NoProgram && s.ProjectName.Length == 0
            ? NoProgramText
            : $"{s.ProjectName} from {s.FileName}" + (s.ImportedUtc is { } at ? $", imported {at.ToLocalTime():yyyy-MM-dd HH:mm}." : ".");
        Error = string.IsNullOrEmpty(s.Error) ? null : s.Error;
        if (_warningCount != s.Warnings.Count || Warnings != string.Join("\n", s.Warnings))
        {
            _warningCount = s.Warnings.Count;
            Warnings = string.Join("\n", s.Warnings);
            OnPropertyChanged(nameof(HasWarnings));
            OnPropertyChanged(nameof(WarningsHeader));
        }
        SyncSections(s);
        if (old != _state) CommandManager.InvalidateRequerySuggested();
    }

    private void SyncSections(PlcProgramStatus s)
    {
        bool same = s.ProgramVersion == _sectionsVersion && Sections.Count == s.Sections.Count;
        if (same)
        {
            // Statuses change (e.g. a section that halted); replace changed rows in place to keep the selection.
            for (int i = 0; i < Sections.Count; i++)
                if (Sections[i] != s.Sections[i])
                {
                    bool selected = ReferenceEquals(Sections[i], _selectedSection);
                    Sections[i] = s.Sections[i];
                    if (selected) { _selectedSection = Sections[i]; OnPropertyChanged(nameof(SelectedSection)); }
                }
            return;
        }
        _sectionsVersion = s.ProgramVersion;
        var keep = _selectedSection?.Name;
        Sections.Clear();
        foreach (var section in s.Sections) Sections.Add(section);
        _selectedSection = null;
        SelectedSection = Sections.FirstOrDefault(x => x.Name == keep) ?? Sections.FirstOrDefault();
        if (SelectedSection == null) SourceText = NoSectionText;
        else SourceText = _host.GetSectionSource(SelectedSection.Name) ?? string.Empty;
    }

    public static string Describe(PlcRunState state) => state switch
    {
        PlcRunState.Offline => "Device stopped",
        PlcRunState.Stopped => "STOP",
        PlcRunState.Running => "RUN",
        PlcRunState.Halted => "HALT",
        _ => "No Program",
    };

    private static PlcProgramStatus FromDto(PlcStatusDto d) => new()
    {
        State = Enum.TryParse<PlcRunState>(d.State, out var st) ? st : PlcRunState.NoProgram,
        ProjectName = d.ProjectName,
        FileName = d.FileName,
        ImportedUtc = d.ImportedUtc,
        Error = d.Error,
        Cycles = d.Cycles,
        LastScanMs = d.LastScanMs,
        MaxScanMs = d.MaxScanMs,
        PeriodMs = d.PeriodMs,
        VariableCount = d.VariableCount,
        ProgramVersion = d.ProgramVersion,
        Sections = d.Sections.Select(x => new PlcSectionInfo(x.Task, x.Name, x.Language, x.Runs, x.Status)).ToList(),
        Warnings = d.Warnings,
    };

    private void Command(string action, Action local)
    {
        if (RemoteSession.Current is { } remote) remote.Fire(c => c.PlcCommandAsync(_device.Name, action));
        else local();
        Refresh();
    }

    private void ColdStart()
    {
        if (!MessageDialog.Confirm("Reset every variable to its initial value, as after a power cycle? A program in RUN restarts; one in STOP stays in STOP.", "Cold Start")) return;
        Command("coldstart", _host.ColdStart);
    }

    private async Task ImportAsync()
    {
        var dlg = new OpenFileDialog { Title = "Import Program", Filter = FileFilter };
        if (dlg.ShowDialog() != true) return;
        var file = Path.GetFileName(dlg.FileName);
        if (_device.Tags.Count > 0
            && !MessageDialog.Confirm($"Replace the program and all {_device.Tags.Count} tags of this device with the contents of {file}?", "Import Program"))
            return;
        PlcImportResult result;
        try
        {
            var bytes = await File.ReadAllBytesAsync(dlg.FileName);
            result = _host.ImportProgram(file, bytes);
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            MessageDialog.Show(ex.Message, "Import Program", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        // In remote mode the program travels in the device settings and the tags with the project, so the next push
        // gives the server the same program; the local copy only mirrors it.
        await _device.ReplaceTagsAsync(result.Tags);
        RemoteSession.Current?.Fire(_ => Task.CompletedTask);
        _sectionsVersion = -1;
        Refresh();
        var message = result.Warnings.Count == 0 ? result.Summary : $"{result.Summary}\n\n{result.Warnings.Count} warnings: see the list on the Program tab.";
        MessageDialog.Show(message, "Import Program", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
