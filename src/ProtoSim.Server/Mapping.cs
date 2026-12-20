using ProtoSim.Core.Data;
using ProtoSim.Core.Network;
using ProtoSim.Core.Project;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;
using ProtoSim.Remote.Contracts;
using ProtoSim.Runtime;

namespace ProtoSim.Server;

/// <summary>Converts runtime objects to and from the API's messages.</summary>
internal static class Mapping
{
    public static DeviceDto ToDto(this RuntimeDevice d) => new()
    {
        Name = d.Name,
        PluginId = d.Plugin.Id,
        Protocol = d.Plugin.DisplayName,
        Endpoint = d.Endpoint,
        State = d.State.ToString(),
        LastError = d.LastError,
        AutoStart = d.AutoStart,
        TagCount = d.Tags.Count,
        ActiveConnections = d.Statistics.ActiveConnections,
        Requests = d.Statistics.Requests,
        Exceptions = d.Statistics.Exceptions,
        RequestsPerSecond = d.RequestsPerSecond,
        ScenarioRunning = d.IsScenarioRunning,
        ScenarioStatus = d.ScenarioStatus,
    };

    public static DeviceDetailDto ToDetailDto(this RuntimeDevice d) => new()
    {
        Device = d.ToDto(),
        AddressHelp = d.Plugin.AddressHelp,
        Settings = ProjectSerializer.ToElement(d.Settings),
        Faults = d.Faults.ToDto(),
        Scenario = d.ScenarioText,
    };

    public static FaultsDto ToDto(this FaultSettings f) => new()
    {
        ResponseDelayMs = f.ResponseDelayMs,
        DelayJitterMs = f.DelayJitterMs,
        DropResponsePercent = f.DropResponsePercent,
        ErrorResponsePercent = f.ErrorResponsePercent,
        ErrorCode = f.ErrorCode,
        DisconnectPercent = f.DisconnectPercent,
    };

    public static FaultSettings ToModel(this FaultsDto f) => new()
    {
        ResponseDelayMs = Math.Clamp(f.ResponseDelayMs, 0, 60_000),
        DelayJitterMs = Math.Clamp(f.DelayJitterMs, 0, 60_000),
        DropResponsePercent = Math.Clamp(f.DropResponsePercent, 0, 100),
        ErrorResponsePercent = Math.Clamp(f.ErrorResponsePercent, 0, 100),
        ErrorCode = f.ErrorCode,
        DisconnectPercent = Math.Clamp(f.DisconnectPercent, 0, 100),
    };

    public static TagDto ToDto(this SimTag t, RuntimeDevice device) => new()
    {
        Name = t.Name,
        Address = t.Address,
        DataType = t.DataType.ToString(),
        WordOrder = t.WordOrder.ToString(),
        Description = t.Description,
        Writable = t.Writable,
        Simulation = t.Simulation.ToDto(),
        Value = RuntimeDevice.ReadText(t),
        Error = device.TagError(t),
    };

    public static SimulationDto ToDto(this SimulationSettings s) => new()
    {
        Enabled = s.Enabled,
        Kind = s.Kind.ToString(),
        Min = s.Min,
        Max = s.Max,
        PeriodSeconds = s.PeriodSeconds,
        Step = s.Step,
        IntervalMs = s.IntervalMs,
    };

    public static SimulationSettings ToModel(this SimulationDto s) => new()
    {
        Enabled = s.Enabled,
        Kind = ParseEnum<SimulationKind>(s.Kind, "simulation kind"),
        Min = s.Min,
        Max = s.Max,
        PeriodSeconds = Math.Max(0.1, s.PeriodSeconds),
        Step = s.Step,
        IntervalMs = Math.Clamp(s.IntervalMs, 10, 3_600_000),
    };

    public static SimTag ToNewTag(this TagDto t) => new()
    {
        Name = t.Name.Trim(),
        Address = t.Address,
        DataType = ParseEnum<TagDataType>(t.DataType, "data type"),
        WordOrder = ParseEnum<WordOrder>(t.WordOrder, "word order"),
        Description = t.Description,
        Simulation = t.Simulation.ToModel(),
        Writable = t.Writable,
    };

    public static T ParseEnum<T>(string? text, string what) where T : struct, Enum =>
        Enum.TryParse<T>(text, ignoreCase: true, out var v) && Enum.IsDefined(v)
            ? v
            : throw new ArgumentException($"'{text}' is not a valid {what}. Use one of: {string.Join(", ", Enum.GetNames<T>())}.");

    public static LinkDto ToDto(this NetworkLink l) => new()
    {
        Name = l.Name,
        Protocol = l.Plugin.DisplayName,
        Endpoint = l.Endpoint,
        State = l.State.ToString(),
        AutoStart = l.AutoStart,
        Points = l.Points.Count,
        Cycles = l.Cycles,
        Failures = l.Failures,
        LastMessage = l.LastMessage,
    };

    public static PluginDto ToDto(this IProtocolPlugin p) => new()
    {
        Id = p.Id,
        DisplayName = p.DisplayName,
        Description = p.Description,
        AddressHelp = p.AddressHelp,
        SupportsClient = p.SupportsClient,
    };

    public static PlcStatusDto ToDto(this Core.Protocols.PlcProgramStatus s) => new()
    {
        State = s.State.ToString(),
        ProjectName = s.ProjectName,
        FileName = s.FileName,
        ImportedUtc = s.ImportedUtc,
        Error = s.Error,
        Cycles = s.Cycles,
        LastScanMs = s.LastScanMs,
        MaxScanMs = s.MaxScanMs,
        PeriodMs = s.PeriodMs,
        VariableCount = s.VariableCount,
        ProgramVersion = s.ProgramVersion,
        Sections = s.Sections.Select(x => new PlcSectionDto { Task = x.Task, Name = x.Name, Language = x.Language, Runs = x.Runs, Status = x.Status }).ToList(),
        Warnings = [.. s.Warnings],
    };
}
