using ProtoSim.Core.Diagnostics;
using ProtoSim.Remote.Contracts;
using ProtoSim.Runtime;

namespace ProtoSim.Server;

/// <summary>Everything that changes while the project runs, in one response the desktop app polls about once a second.</summary>
internal static class State
{
    public static RuntimeStateDto Build(SimulatorRuntime rt, string? device, long after)
    {
        var state = new RuntimeStateDto
        {
            SimulationEnabled = rt.SimulationEnabled,
            LogicRunning = rt.LogicRunning,
            Revision = rt.Revision,
            Unsaved = rt.HasUnsavedChanges,
            Warnings = rt.Warnings,
        };
        foreach (var d in rt.Devices)
        {
            var s = d.Statistics;
            var ds = new DeviceStateDto
            {
                Name = d.Name,
                State = d.State.ToString(),
                LastError = d.LastError,
                Statistics = new StatisticsDto
                {
                    Requests = s.Requests, Responses = s.Responses, Exceptions = s.Exceptions, Dropped = s.Dropped,
                    Malformed = s.Malformed, BytesIn = s.BytesIn, BytesOut = s.BytesOut,
                    ActiveConnections = s.ActiveConnections, TotalConnections = s.TotalConnections, RequestsPerSecond = d.RequestsPerSecond,
                },
                ScenarioRunning = d.Scenario != null,
                ScenarioElapsedSeconds = d.Scenario?.ElapsedSeconds ?? 0,
                ScenarioDurationSeconds = d.Scenario?.DurationSeconds ?? 0,
                ScenarioStep = d.Scenario?.CurrentStep ?? string.Empty,
                ScenarioErrors = d.Scenario?.Errors ?? 0,
                ReplayRunning = d.Replayer != null,
                ReplayName = d.Replayer != null ? d.ReplayName : string.Empty,
                ReplayPositionSeconds = d.Replayer?.PositionSeconds ?? 0,
                ReplayDurationSeconds = d.Replayer?.DurationSeconds ?? 0,
                ReplaySpeed = d.Replayer?.Speed ?? 0,
                ReplayLoop = d.Replayer?.Loop ?? false,
                ReplayLoops = d.Replayer?.Loops ?? 0,
                ReplayErrors = d.Replayer?.Errors ?? 0,
                Tags = d.Tags.Select(t => new TagStateDto { Name = t.Name, Value = RuntimeDevice.ReadText(t), SourceWritable = t.SourceWritable, SourceError = t.SourceError, Error = d.TagError(t) }).ToList(),
            };
            if (string.Equals(d.Name, device, StringComparison.OrdinalIgnoreCase))
            {
                ds.Log = Log(d.Log, after);
                ds.Connections = d.Connections.Select(c => new ConnectionDto
                {
                    Id = c.Id, RemoteEndPoint = c.RemoteEndPoint, ConnectedAt = c.ConnectedAt, Requests = c.Requests, LastActivity = c.LastActivity,
                }).ToList();
                if (d.DataModel is Core.Protocols.IPlcProgramHost program) ds.Program = program.GetStatus().ToDto();
            }
            state.Devices.Add(ds);
        }
        foreach (var c in rt.Clients)
        {
            state.Clients.Add(new ClientStateDto
            {
                Id = c.Id, Running = c.IsRunning, Error = c.Error,
                Tags = c.Tags.Select(t => new ClientTagStateDto { Id = t.Id, Value = t.Value == null ? null : t.ValueText, Error = t.Error, Writable = t.Writable }).ToList(),
            });
        }
        foreach (var l in rt.Links)
        {
            state.Links.Add(new LinkStateDto
            {
                Name = l.Name,
                Running = l.IsRunning,
                LastSuccess = l.LastSuccess,
                LastMessage = l.LastMessage,
                Cycles = l.Cycles,
                Failures = l.Failures,
                Writes = l.Writes,
                LastElapsed = l.LastElapsed,
                Points = l.Points.Select(p => new LinkPointStateDto { Value = p.Value, Status = p.Status, HasError = p.HasError }).ToList(),
            });
        }
        var stats = rt.LogicStatistics;
        state.LogicStats = new LogicStatsDto
        {
            Running = rt.LogicRunning, ScanMs = stats.ScanMs, Cycles = stats.Cycles, Overruns = stats.Overruns,
            LastCycleMs = stats.LastCycleMs, MaxCycleMs = stats.MaxCycleMs,
        };
        if (rt.LogicRunning)
        {
            foreach (var i in rt.LogicInstances)
            {
                if (rt.LogicSnapshot(i.Id) is not { } snap) continue;
                state.Logic[i.Id] = new ProgramStateDto
                {
                    Scans = snap.Scans,
                    LastScanMs = snap.LastScanMs,
                    Blocks = snap.Blocks.ToDictionary(b => b.Key, b => new BlockStateDto { Inputs = b.Value.Inputs, Outputs = b.Value.Outputs, Error = b.Value.Error }),
                    Problems = snap.Problems.ToList(),
                };
            }
        }
        return state;
    }

    private static List<LogEntryDto> Log(LogBuffer log, long after) => log.Since(after).Select(e => new LogEntryDto
    {
        Seq = e.Seq,
        Timestamp = e.Entry.Timestamp,
        Direction = e.Entry.Direction.ToString(),
        Remote = e.Entry.Remote,
        Summary = e.Entry.Summary,
    }).ToList();
}
