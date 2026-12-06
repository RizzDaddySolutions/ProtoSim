using ProtoSim.Core.Diagnostics;
using ProtoSim.Remote.Contracts;
using ProtoSim.Runtime;

namespace ProtoSim.Server;

/// <summary>Everything that changes while the project runs, in one response the desktop app polls about once a second.</summary>
internal static class State
{
    public static RuntimeStateDto Build(SimulatorRuntime rt, string? device, long after, string? client, long clientAfter)
    {
        var state = new RuntimeStateDto
        {
            SimulationEnabled = rt.SimulationEnabled,
            LogicRunning = rt.LogicRunning,
            Revision = rt.Revision,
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
                Tags = d.Tags.Select(t => new TagStateDto { Name = t.Name, Value = RuntimeDevice.ReadText(t) }).ToList(),
            };
            if (string.Equals(d.Name, device, StringComparison.OrdinalIgnoreCase))
            {
                ds.Log = Log(d.Log, after);
                ds.Connections = d.Connections.Select(c => new ConnectionDto
                {
                    Id = c.Id, RemoteEndPoint = c.RemoteEndPoint, ConnectedAt = c.ConnectedAt, Requests = c.Requests, LastActivity = c.LastActivity,
                }).ToList();
            }
            state.Devices.Add(ds);
        }
        foreach (var c in rt.Clients)
        {
            var cs = new ClientStateDto
            {
                Name = c.Name,
                Polling = c.IsPolling,
                Successes = c.Successes,
                Failures = c.Failures,
                LastSuccess = c.LastSuccess,
                LastMessage = c.LastMessage,
                LastElapsed = c.LastElapsed == TimeSpan.Zero ? string.Empty : $"{c.LastElapsed.TotalMilliseconds:F1} ms",
            };
            if (string.Equals(c.Name, client, StringComparison.OrdinalIgnoreCase))
            {
                cs.Rows = c.LastRows.Select(r => new ResultRowDto { Address = r.Address, Raw = r.Raw, Value = r.Value }).ToList();
                cs.Log = Log(c.Log, clientAfter);
            }
            state.Clients.Add(cs);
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
        if (rt.LogicRunning)
        {
            foreach (var p in rt.LogicPrograms)
            {
                if (rt.LogicSnapshot(p.Id) is not { } snap) continue;
                state.Logic[p.Id] = new ProgramStateDto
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
