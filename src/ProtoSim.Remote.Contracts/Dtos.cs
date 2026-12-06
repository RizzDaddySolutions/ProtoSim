using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProtoSim.Remote.Contracts;

// Messages of the ProtoSim server's configuration API (/api/...), shared by the server and ProtoSim Remote.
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
    public int Devices { get; set; }
    public int DevicesRunning { get; set; }
    public int Clients { get; set; }
    public int ClientsPolling { get; set; }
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

public sealed class ClientDto
{
    public string Name { get; set; } = string.Empty;
    public string Protocol { get; set; } = string.Empty;
    public string Endpoint { get; set; } = string.Empty;
    public bool Polling { get; set; }
    public bool AutoPoll { get; set; }
    public int PollIntervalMs { get; set; }
    public long Successes { get; set; }
    public long Failures { get; set; }
    public bool LastSuccess { get; set; } = true;
    public string LastMessage { get; set; } = string.Empty;
    public int Mappings { get; set; }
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
