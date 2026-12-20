using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProtoSim.Remote.Contracts;

// Messages of the ProtoSim server's configuration API (/api/...), shared by the server and the desktop app.
// Enums travel as strings and property names as camelCase (see RemoteJson.Options).

public static class RemoteJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };
}

public sealed class ServerInfoDto
{
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string? ProjectPath { get; set; }
    public string ProjectName { get; set; } = "Untitled";
    public bool SimulationEnabled { get; set; }
    public bool LogicRunning { get; set; }
    public bool LogicAutoRun { get; set; }
    public int LogicPrograms { get; set; }
    public int LogicInstances { get; set; }
    public int LogicScanMs { get; set; }
    public int Devices { get; set; }
    public int DevicesRunning { get; set; }
    public int Clients { get; set; }
    public int ClientsRunning { get; set; }
    public int Links { get; set; }
    public int LinksRunning { get; set; }
    public DateTime StartedUtc { get; set; }
    public IReadOnlyList<string> Warnings { get; set; } = [];
}

public sealed class PluginDto
{
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string AddressHelp { get; set; } = string.Empty;
    public bool SupportsClient { get; set; }
}

public sealed class DeviceDto
{
    public string Name { get; set; } = string.Empty;
    public string PluginId { get; set; } = string.Empty;
    public string Protocol { get; set; } = string.Empty;
    public string Endpoint { get; set; } = string.Empty;
    /// <summary>Stopped, Starting, Running, Stopping or Faulted.</summary>
    public string State { get; set; } = "Stopped";
    public string? LastError { get; set; }
    public bool AutoStart { get; set; }
    public int TagCount { get; set; }
    public long ActiveConnections { get; set; }
    public long Requests { get; set; }
    public long Exceptions { get; set; }
    public double RequestsPerSecond { get; set; }
    public bool ScenarioRunning { get; set; }
    public string ScenarioStatus { get; set; } = string.Empty;
}

public sealed class DeviceDetailDto
{
    public DeviceDto Device { get; set; } = new();
    public string AddressHelp { get; set; } = string.Empty;
    /// <summary>The plugin's own server settings (port, unit id, ...), editable while the device is stopped.</summary>
    public JsonElement? Settings { get; set; }
    public FaultsDto Faults { get; set; } = new();
    public string? Scenario { get; set; }
}

public sealed class NewDeviceDto
{
    public string PluginId { get; set; } = string.Empty;
    public string? Name { get; set; }
    /// <summary>Add the plugin's sample tags.</summary>
    public bool SampleTags { get; set; } = true;
}

public sealed class DeviceUpdateDto
{
    public string? Name { get; set; }
    public bool? AutoStart { get; set; }
    public JsonElement? Settings { get; set; }
    public FaultsDto? Faults { get; set; }
    public string? Scenario { get; set; }
}

public sealed class FaultsDto
{
    public int ResponseDelayMs { get; set; }
    public int DelayJitterMs { get; set; }
    public double DropResponsePercent { get; set; }
    public double ErrorResponsePercent { get; set; }
    public int ErrorCode { get; set; } = 4;
    public double DisconnectPercent { get; set; }
}

public sealed class SimulationDto
{
    public bool Enabled { get; set; } = true;
    /// <summary>None, Ramp, Sine, Triangle, Square, Random, RandomWalk, Counter or Toggle.</summary>
    public string Kind { get; set; } = "None";
    public double Min { get; set; }
    public double Max { get; set; } = 100;
    public double PeriodSeconds { get; set; } = 10;
    public double Step { get; set; } = 1;
    public int IntervalMs { get; set; } = 500;
}

public sealed class TagDto
{
    public string Name { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    /// <summary>Bool, Int16, UInt16, Int32, UInt32, Int64, UInt64, Float32, Float64 or String.</summary>
    public string DataType { get; set; } = "UInt16";
    public string WordOrder { get; set; } = "ABCD";
    public string Description { get; set; } = string.Empty;
    public bool Writable { get; set; }
    public SimulationDto Simulation { get; set; } = new();
    /// <summary>Live value (read only in listings; set it through the value endpoint).</summary>
    public string? Value { get; set; }
    public string? Error { get; set; }
}

public sealed class TagValueDto
{
    public string Value { get; set; } = string.Empty;
}

public sealed class SimulationSwitchDto
{
    public bool Enabled { get; set; }
}

public sealed class LinkDto
{
    public string Name { get; set; } = string.Empty;
    public string Protocol { get; set; } = string.Empty;
    public string Endpoint { get; set; } = string.Empty;
    public string State { get; set; } = "Stopped";
    public bool AutoStart { get; set; }
    public int Points { get; set; }
    public long Cycles { get; set; }
    public long Failures { get; set; }
    public string LastMessage { get; set; } = string.Empty;
}

public sealed class LogEntryDto
{
    public long Seq { get; set; }
    public DateTime Timestamp { get; set; }
    /// <summary>Rx, Tx, Info, Warning or Error.</summary>
    public string Direction { get; set; } = string.Empty;
    public string Remote { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
}

public sealed class ProblemDto
{
    public string Error { get; set; } = string.Empty;
}

// ---- Live state, polled by the desktop app while it is connected to a server ----

public sealed class StatisticsDto
{
    public long Requests { get; set; }
    public long Responses { get; set; }
    public long Exceptions { get; set; }
    public long Dropped { get; set; }
    public long Malformed { get; set; }
    public long BytesIn { get; set; }
    public long BytesOut { get; set; }
    public long ActiveConnections { get; set; }
    public long TotalConnections { get; set; }
    public double RequestsPerSecond { get; set; }
}

public sealed class ConnectionDto
{
    public long Id { get; set; }
    public string RemoteEndPoint { get; set; } = string.Empty;
    public DateTime ConnectedAt { get; set; }
    public long Requests { get; set; }
    public DateTime LastActivity { get; set; }
}

public sealed class TagStateDto
{
    public string Name { get; set; } = string.Empty;
    public string? Value { get; set; }
    public bool SourceWritable { get; set; }
    public string? SourceError { get; set; }

    /// <summary>Why the tag's address can't be used, or null.</summary>
    public string? Error { get; set; }
}

public sealed class ClientBrowseTagDto
{
    public string Name { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string DataType { get; set; } = string.Empty;
    public bool Writable { get; set; }
}

public sealed class ClientTagStateDto
{
    public string Id { get; set; } = string.Empty;
    public string? Value { get; set; }
    public string? Error { get; set; }
    public bool Writable { get; set; }
}

public sealed class ClientStateDto
{
    public string Id { get; set; } = string.Empty;
    public bool Running { get; set; }
    public string? Error { get; set; }
    public List<ClientTagStateDto> Tags { get; set; } = [];
}

public sealed class DeviceStateDto
{
    public string Name { get; set; } = string.Empty;
    public string State { get; set; } = "Stopped";
    public string? LastError { get; set; }
    public StatisticsDto Statistics { get; set; } = new();
    public bool ScenarioRunning { get; set; }
    public double ScenarioElapsedSeconds { get; set; }
    public double ScenarioDurationSeconds { get; set; }
    public string ScenarioStep { get; set; } = string.Empty;
    public int ScenarioErrors { get; set; }
    public bool ReplayRunning { get; set; }
    public string ReplayName { get; set; } = string.Empty;
    public double ReplayPositionSeconds { get; set; }
    public double ReplayDurationSeconds { get; set; }
    public double ReplaySpeed { get; set; }
    public bool ReplayLoop { get; set; }
    public int ReplayLoops { get; set; }
    public int ReplayErrors { get; set; }
    public List<TagStateDto> Tags { get; set; } = [];
    /// <summary>Only for the device asked about with ?device=.</summary>
    public List<LogEntryDto>? Log { get; set; }
    public List<ConnectionDto>? Connections { get; set; }

    /// <summary>The Program tab of an emulated PLC; only for the device asked about with ?device=.</summary>
    public PlcStatusDto? Program { get; set; }
}

/// <summary>Run state and statistics of a PLC program (the Program tab).</summary>
public sealed class PlcStatusDto
{
    /// <summary>NoProgram, Offline, Stopped, Running or Halted.</summary>
    public string State { get; set; } = "NoProgram";
    public string ProjectName { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public DateTime? ImportedUtc { get; set; }
    public string? Error { get; set; }
    public long Cycles { get; set; }
    public double LastScanMs { get; set; }
    public double MaxScanMs { get; set; }
    public int PeriodMs { get; set; }
    public int VariableCount { get; set; }
    public long ProgramVersion { get; set; }
    public List<PlcSectionDto> Sections { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
}

public sealed class PlcSectionDto
{
    public string Task { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;
    public bool Runs { get; set; }
    public string Status { get; set; } = string.Empty;
}

/// <summary>Result of importing a PLC program on the server.</summary>
public sealed class PlcImportDto
{
    public string Summary { get; set; } = string.Empty;
    public int TagCount { get; set; }
    public List<string> Warnings { get; set; } = [];
}

public sealed class LinkPointStateDto
{
    public string Value { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public bool HasError { get; set; }
}

public sealed class LinkStateDto
{
    public string Name { get; set; } = string.Empty;
    public bool Running { get; set; }
    public bool LastSuccess { get; set; } = true;
    public string LastMessage { get; set; } = string.Empty;
    public long Cycles { get; set; }
    public long Failures { get; set; }
    public long Writes { get; set; }
    public string LastElapsed { get; set; } = string.Empty;
    public List<LinkPointStateDto> Points { get; set; } = [];
}

public sealed class BlockStateDto
{
    public double[] Inputs { get; set; } = [];
    public double[] Outputs { get; set; } = [];
    public string? Error { get; set; }
}

public sealed class ProgramStateDto
{
    public long Scans { get; set; }
    public double LastScanMs { get; set; }
    public Dictionary<string, BlockStateDto> Blocks { get; set; } = [];
    public List<string> Problems { get; set; } = [];
}

public sealed class RuntimeStateDto
{
    public bool SimulationEnabled { get; set; }
    public bool LogicRunning { get; set; }
    /// <summary>Changes whenever the project's configuration changes on the server.</summary>
    public long Revision { get; set; }
    /// <summary>The server has changes it hasn't written to its project file yet; false from servers that predate this.</summary>
    public bool Unsaved { get; set; }
    public List<DeviceStateDto> Devices { get; set; } = [];
    public List<LinkStateDto> Links { get; set; } = [];
    public List<ClientStateDto> Clients { get; set; } = [];
    /// <summary>Live values of every enabled logic program instance while logic runs, by instance id.</summary>
    public Dictionary<string, ProgramStateDto> Logic { get; set; } = [];
    /// <summary>The logic engine's scan cycle; null from servers that predate the fixed scan rate.</summary>
    public LogicStatsDto? LogicStats { get; set; }
    public IReadOnlyList<string> Warnings { get; set; } = [];
}

/// <summary>How the logic engine's fixed-rate scan cycle is keeping up.</summary>
public sealed class LogicStatsDto
{
    public bool Running { get; set; }
    public int ScanMs { get; set; }
    public long Cycles { get; set; }
    public long Overruns { get; set; }
    public double LastCycleMs { get; set; }
    public double MaxCycleMs { get; set; }
}

public sealed class LogicScanRateDto
{
    public int ScanMs { get; set; }
}

public sealed class LogicImportResultDto
{
    public int ProgramsAdded { get; set; }
    public int ProgramsReplaced { get; set; }
    public int InstancesAdded { get; set; }
    public int InstancesUpdated { get; set; }
    public List<string> Warnings { get; set; } = [];
}

public sealed class AreaValuesDto
{
    public int Start { get; set; }
    public ushort[] Values { get; set; } = [];

    /// <summary>Display addresses of the values (e.g. "40001"), in responses only.</summary>
    public List<string>? Addresses { get; set; }
}

/// <summary>A recording (the offset_s,tag,value CSV) to play back into a device's tags on the server.</summary>
public sealed class ReplayRequestDto
{
    public string Name { get; set; } = string.Empty;
    public string Csv { get; set; } = string.Empty;
    public double Speed { get; set; } = 1;
    public bool Loop { get; set; }
}

public sealed class ReplayStartedDto
{
    /// <summary>Recorded tags the device doesn't have; their values are skipped.</summary>
    public List<string> MissingTags { get; set; } = [];
}
