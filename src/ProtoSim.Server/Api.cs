using System.Reflection;
using System.Text.Json;
using ProtoSim.Core.Logic;
using ProtoSim.Core.Project;
using ProtoSim.Core.Simulation;
using ProtoSim.Remote.Contracts;
using ProtoSim.Runtime;

namespace ProtoSim.Server;

/// <summary>The configuration API under /api. Every call needs the bearer token (see <see cref="TokenAuth"/>).</summary>
internal static class Api
{
    public static readonly string Version = typeof(Api).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
                                            ?? typeof(Api).Assembly.GetName().Version?.ToString(3) ?? "";

    private static IResult Problem(string message, int status = StatusCodes.Status400BadRequest) =>
        Results.Json(new ProblemDto { Error = message }, RemoteJson.Options, statusCode: status);

    private static IResult NotFound(string what) => Problem($"No {what}.", StatusCodes.Status404NotFound);

    private static IResult Ok<T>(T value) => Results.Json(value, RemoteJson.Options);

    /// <summary>Numbered traffic of each client session, filled when the browser asks for it.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Core.Protocols.ClientSession, LogBuffer> ClientLogs = new();

    /// <summary>Runs a configuration change under the runtime's lock and turns bad input into 400 responses.</summary>
    private static async Task<IResult> Change(SimulatorRuntime rt, Func<Task<IResult>> action)
    {
        try { return await rt.LockedAsync(action); }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or InvalidOperationException or JsonException or NotSupportedException)
        {
            return Problem(ex.Message);
        }
    }

    /// <summary>Applies the given properties on top of the current settings, so a client can send only what changed.</summary>
    internal static object? MergeSettings(object current, JsonElement changes, Type type)
    {
        if (changes.ValueKind != JsonValueKind.Object) throw new ArgumentException("Settings must be a JSON object.");
        var merged = System.Text.Json.Nodes.JsonNode.Parse(ProjectSerializer.ToElement(current).GetRawText())!.AsObject();
        foreach (var p in changes.EnumerateObject())
        {
            // Match the stored (camelCase) name case-insensitively so "Port" and "port" both work.
            var key = merged.Select(kv => kv.Key).FirstOrDefault(k => string.Equals(k, p.Name, StringComparison.OrdinalIgnoreCase)) ?? p.Name;
            merged[key] = System.Text.Json.Nodes.JsonNode.Parse(p.Value.GetRawText());
        }
        return merged.Deserialize(type, ProjectSerializer.Options);
    }

    public static void Map(WebApplication app, SimulatorRuntime rt, ServerConfig config)
    {
        var started = DateTime.UtcNow;
        var api = app.MapGroup("/api");

        // ---- Server ----

        api.MapGet("/info", () => Ok(new ServerInfoDto
        {
            Name = Environment.MachineName,
            Version = Version,
            ProjectPath = rt.ProjectPath,
            ProjectName = rt.ProjectPath == null ? "Untitled" : Path.GetFileNameWithoutExtension(rt.ProjectPath),
            SimulationEnabled = rt.SimulationEnabled,
            LogicRunning = rt.LogicRunning,
            LogicAutoRun = rt.LogicAutoRun,
            LogicPrograms = rt.LogicPrograms.Count,
            LogicInstances = rt.LogicInstances.Count,
            LogicScanMs = rt.LogicScanMs,
            Devices = rt.Devices.Count,
            DevicesRunning = rt.Devices.Count(d => d.IsRunning),
            Clients = rt.Clients.Count,
            ClientsRunning = rt.Clients.Count(c => c.IsRunning),
            Links = rt.Links.Count,
            LinksRunning = rt.Links.Count(l => l.IsRunning),
            StartedUtc = started,
            Warnings = rt.Warnings,
        }));

        api.MapGet("/plugins", () => Ok(rt.Catalog.Plugins.Select(p => p.ToDto()).ToList()));

        // Protocol settings, client capabilities and enums, so the browser client can build its editors.
        var schema = new Lazy<SchemaDto>(() => Schema.Build(rt.Catalog));
        api.MapGet("/schema", () => Ok(schema.Value));
        api.MapGet("/logic/blocks", () => Ok(Schema.Blocks()));

        api.MapPut("/simulation", (SimulationSwitchDto body) =>
        {
            rt.SimulationEnabled = body.Enabled;
            config.SimulationEnabled = body.Enabled;
            config.Save();
            return Results.NoContent();
        });

        // ---- Project file ----

        api.MapGet("/project", async () =>
        {
            var doc = await rt.ToDocumentAsync();
            var json = JsonSerializer.Serialize(doc, ProjectSerializer.Options);
            var name = rt.ProjectPath == null ? "project.psim" : Path.GetFileName(rt.ProjectPath);
            return Results.File(System.Text.Encoding.UTF8.GetBytes(json), "application/json", name);
        });

        api.MapPut("/project", async (HttpRequest request) =>
        {
            ProjectDocument? doc;
            try { doc = await JsonSerializer.DeserializeAsync<ProjectDocument>(request.Body, ProjectSerializer.Options); }
            catch (JsonException ex) { return Problem($"That isn't a ProtoSim project: {ex.Message}"); }
            if (doc == null) return Problem("The project is empty.");
            await rt.ReplaceAsync(doc);
            return Results.NoContent();
        });

        api.MapPut("/project/apply", async (HttpRequest request) =>
        {
            ProjectDocument? doc;
            try { doc = await JsonSerializer.DeserializeAsync<ProjectDocument>(request.Body, ProjectSerializer.Options); }
            catch (JsonException ex) { return Problem($"That isn't a ProtoSim project: {ex.Message}"); }
            if (doc == null) return Problem("The project is empty.");
            await rt.ApplyAsync(doc);
            return Ok(new { revision = rt.Revision });
        });

        api.MapGet("/state", (string? device, long? after) =>
            Ok(State.Build(rt, device, after ?? 0)));

        api.MapPost("/project/save", async () =>
        {
            await rt.SaveAsync();
            return Results.NoContent();
        });

        // ---- Devices ----

        api.MapGet("/devices", () => Ok(rt.Devices.Select(d => d.ToDto()).ToList()));

        api.MapPost("/devices", (NewDeviceDto body) => Change(rt, () =>
        {
            var plugin = rt.Catalog.Find(body.PluginId);
            if (plugin == null) return Task.FromResult(NotFound($"protocol '{body.PluginId}'"));
            var d = rt.AddDevice(plugin, body.Name, body.SampleTags);
            return Task.FromResult(Ok(d.ToDetailDto()));
        }));

        api.MapPost("/devices/start-all", () => Change(rt, async () =>
        {
            foreach (var d in rt.Devices) await d.StartAsync();
            return Results.NoContent();
        }));

        api.MapPost("/devices/stop-all", () => Change(rt, async () =>
        {
            foreach (var d in rt.Devices) await d.StopAsync();
            return Results.NoContent();
        }));

        api.MapGet("/devices/{name}", (string name) =>
            rt.FindDevice(name) is { } d ? Ok(d.ToDetailDto()) : NotFound($"device '{name}'"));

        api.MapPatch("/devices/{name}", (string name, DeviceUpdateDto body) => Change(rt, () =>
        {
            if (rt.FindDevice(name) is not { } d) return Task.FromResult(NotFound($"device '{name}'"));
            if (!string.IsNullOrWhiteSpace(body.Name) && !string.Equals(body.Name.Trim(), d.Name, StringComparison.Ordinal))
            {
                var newName = body.Name.Trim();
                if (rt.FindDevice(newName) is { } other && !ReferenceEquals(other, d)) throw new InvalidOperationException($"A device named '{newName}' already exists.");
                d.Name = newName;
            }
            if (body.AutoStart is { } autoStart) d.AutoStart = autoStart;
            if (body.Scenario != null) d.ScenarioText = body.Scenario;
            object? settings = body.Settings is { } s ? MergeSettings(d.Settings, s, d.Plugin.ServerSettingsType) : null;
            d.UpdateSettings(settings, body.Faults?.ToModel());
            rt.MarkChanged();
            return Task.FromResult(Ok(d.ToDetailDto()));
        }));

        api.MapDelete("/devices/{name}", (string name) => Change(rt, async () =>
        {
            if (rt.FindDevice(name) is not { } d) return NotFound($"device '{name}'");
            await rt.RemoveDeviceAsync(d);
            return Results.NoContent();
        }));

        api.MapPost("/devices/{name}/duplicate", (string name) => Change(rt, () =>
        {
            if (rt.FindDevice(name) is not { } d) return Task.FromResult(NotFound($"device '{name}'"));
            return Task.FromResult(Ok(rt.DuplicateDevice(d).ToDetailDto()));
        }));

        api.MapPost("/devices/{name}/start", (string name) => Change(rt, async () =>
        {
            if (rt.FindDevice(name) is not { } d) return NotFound($"device '{name}'");
            await d.StartAsync();
            return d.State == Core.Protocols.ServerState.Faulted ? Problem(d.LastError ?? "The device couldn't start.") : Ok(d.ToDto());
        }));

        api.MapPost("/devices/{name}/stop", (string name) => Change(rt, async () =>
        {
            if (rt.FindDevice(name) is not { } d) return NotFound($"device '{name}'");
            await d.StopAsync();
            return Ok(d.ToDto());
        }));

        api.MapPost("/devices/{name}/scenario/run", (string name, double? speed) => Change(rt, () =>
        {
            if (rt.FindDevice(name) is not { } d) return Task.FromResult(NotFound($"device '{name}'"));
            d.RunScenario(Math.Clamp(speed ?? 1, 0.1, 100));
            return Task.FromResult(Ok(d.ToDto()));
        }));

        api.MapPost("/devices/{name}/scenario/stop", (string name) => Change(rt, async () =>
        {
            if (rt.FindDevice(name) is not { } d) return NotFound($"device '{name}'");
            await d.StopScenarioAsync();
            return Ok(d.ToDto());
        }));

        api.MapPost("/devices/{name}/replay", (string name, ReplayRequestDto body) => Change(rt, () =>
        {
            if (rt.FindDevice(name) is not { } d) return Task.FromResult(NotFound($"device '{name}'"));
            var recording = RecordingCsv.Read(new StringReader(body.Csv ?? string.Empty));
            var missing = d.StartReplay(recording, string.IsNullOrWhiteSpace(body.Name) ? "recording" : body.Name.Trim(),
                Math.Clamp(body.Speed, 0.01, 1000), body.Loop);
            return Task.FromResult(Ok(new ReplayStartedDto { MissingTags = missing.ToList() }));
        }));

        api.MapPost("/devices/{name}/replay/stop", (string name) => Change(rt, async () =>
        {
            if (rt.FindDevice(name) is not { } d) return NotFound($"device '{name}'");
            await d.StopReplayAsync();
            return Ok(d.ToDto());
        }));

        api.MapGet("/devices/{name}/log", (string name, long? after) =>
        {
            if (rt.FindDevice(name) is not { } d) return NotFound($"device '{name}'");
            return Ok(d.Log.Since(after ?? 0).Select(e => new LogEntryDto
            {
                Seq = e.Seq,
                Timestamp = e.Entry.Timestamp,
                Direction = e.Entry.Direction.ToString(),
                Remote = e.Entry.Remote,
                Summary = e.Entry.Summary,
            }).ToList());
        });

        api.MapPost("/devices/{name}/connections/{id:long}/drop", (string name, long id) =>
        {
            if (rt.FindDevice(name) is not { } d) return NotFound($"device '{name}'");
            d.DropConnection(id);
            return Results.NoContent();
        });

        api.MapPost("/devices/{name}/statistics/reset", (string name) =>
        {
            if (rt.FindDevice(name) is not { } d) return NotFound($"device '{name}'");
            d.Statistics.Reset();
            return Results.NoContent();
        });

        // Register tables (Modbus coils/registers etc.), for the Data tab.
        api.MapGet("/devices/{name}/areas/{area}", (string name, string area, int? start, int? count) =>
        {
            if (rt.FindDevice(name) is not { } d) return NotFound($"device '{name}'");
            if (d.DataModel.Areas.FirstOrDefault(a => string.Equals(a.ShortName, area, StringComparison.OrdinalIgnoreCase)) is not { } a)
                return NotFound($"area '{area}' on '{name}'");
            int from = Math.Clamp(start ?? 0, 0, a.Count);
            int n = Math.Clamp(count ?? 100, 0, Math.Min(2000, a.Count - from));
            var values = new ushort[n];
            var addresses = new List<string>(n);
            for (int i = 0; i < n; i++)
            {
                values[i] = a.Read(from + i);
                addresses.Add(a.FormatAddress(from + i));
            }
            return Ok(new AreaValuesDto { Start = from, Values = values, Addresses = addresses });
        });

        api.MapPut("/devices/{name}/areas/{area}", (string name, string area, AreaValuesDto body) =>
        {
            if (rt.FindDevice(name) is not { } d) return NotFound($"device '{name}'");
            if (d.DataModel.Areas.FirstOrDefault(a => string.Equals(a.ShortName, area, StringComparison.OrdinalIgnoreCase)) is not { } a)
                return NotFound($"area '{area}' on '{name}'");
            for (int i = 0; i < body.Values.Length; i++)
            {
                int index = body.Start + i;
                if (index >= 0 && index < a.Count) a.Write(index, body.Values[i]);
            }
            return Results.NoContent();
        });

        // ---- Device capabilities (Data, API clients and Database tabs) ----

        api.MapGet("/devices/{name}/capabilities", (string name) => Change(rt, () =>
            Task.FromResult(rt.FindDevice(name) is { } d ? Ok(Schema.Capabilities(d)) : NotFound($"device '{name}'"))));

        api.MapPost("/devices/{name}/credentials/{clientId}/token", (string name, string clientId) => Change(rt, () =>
        {
            if (rt.FindDevice(name) is not { } d) return Task.FromResult(NotFound($"device '{name}'"));
            if (d.DataModel is not Core.Protocols.ICredentialProvider provider) return Task.FromResult(Problem($"'{d.Name}' doesn't issue access tokens."));
            if (provider.Clients.FirstOrDefault(c => c.ClientId == clientId) is not { } client) return Task.FromResult(NotFound($"API client '{clientId}' on '{name}'"));
            if (!client.Enabled) return Task.FromResult(Problem($"API client '{clientId}' is disabled."));
            var token = provider.IssueToken(client);
            return Task.FromResult(Ok(new { token.AccessToken, token.ClientId, token.Scope, token.IssuedUtc, token.ExpiresUtc }));
        }));

        api.MapPost("/devices/{name}/credentials/revoke", (string name) => Change(rt, () =>
        {
            if (rt.FindDevice(name) is not { } d) return Task.FromResult(NotFound($"device '{name}'"));
            if (d.DataModel is not Core.Protocols.ICredentialProvider provider) return Task.FromResult(Problem($"'{d.Name}' doesn't issue access tokens."));
            provider.RevokeAllTokens();
            return Task.FromResult(Results.NoContent());
        }));

        api.MapGet("/devices/{name}/database", (string name) => Change(rt, () =>
        {
            if (rt.FindDevice(name) is not { } d) return Task.FromResult(NotFound($"device '{name}'"));
            if (d.DataModel is not Core.Protocols.IJsonDatabaseHost db) return Task.FromResult(Problem($"'{d.Name}' has no database."));
            return Task.FromResult(Results.File(System.Text.Encoding.UTF8.GetBytes(db.ExportJson()), "application/json", $"{d.Name}-database.json"));
        }));

        api.MapPut("/devices/{name}/database", async (string name, HttpRequest request) =>
        {
            using var reader = new StreamReader(request.Body);
            var json = await reader.ReadToEndAsync();
            return await Change(rt, () =>
            {
                if (rt.FindDevice(name) is not { } d) return Task.FromResult(NotFound($"device '{name}'"));
                if (d.DataModel is not Core.Protocols.IJsonDatabaseHost db) return Task.FromResult(Problem($"'{d.Name}' has no database."));
                db.ImportJson(json);
                return Task.FromResult(Results.NoContent());
            });
        });

        api.MapPost("/devices/{name}/database/recreate", (string name) => Change(rt, () =>
        {
            if (rt.FindDevice(name) is not { } d) return Task.FromResult(NotFound($"device '{name}'"));
            if (d.DataModel is not Core.Protocols.IJsonDatabaseHost db) return Task.FromResult(Problem($"'{d.Name}' has no database."));
            db.Recreate();
            return Task.FromResult(Results.NoContent());
        }));

        // ---- Program tab (emulated PLCs) ----

        api.MapGet("/devices/{name}/program", (string name) =>
        {
            if (rt.FindDevice(name) is not { } d) return NotFound($"device '{name}'");
            if (d.DataModel is not Core.Protocols.IPlcProgramHost host) return Problem($"'{d.Name}' doesn't run a PLC program.");
            return Ok(host.GetStatus().ToDto());
        });

        api.MapGet("/devices/{name}/program/sections/{section}", (string name, string section) =>
        {
            if (rt.FindDevice(name) is not { } d) return NotFound($"device '{name}'");
            if (d.DataModel is not Core.Protocols.IPlcProgramHost host) return Problem($"'{d.Name}' doesn't run a PLC program.");
            var source = host.GetSectionSource(section) ?? host.GetSectionSource(Uri.UnescapeDataString(section));
            return source == null ? NotFound($"section '{section}'") : Results.Text(source, "text/plain; charset=utf-8");
        });

        // The body is the file itself; ?file= gives its name (the extension tells .XEF from .ZEF).
        // Replaces the program and every tag of the device, like Import program… in the desktop app.
        api.MapPost("/devices/{name}/program", async (string name, string? file, HttpRequest request) =>
        {
            using var ms = new MemoryStream();
            await request.Body.CopyToAsync(ms);
            var bytes = ms.ToArray();
            return await Change(rt, () =>
            {
                if (rt.FindDevice(name) is not { } d) return Task.FromResult(NotFound($"device '{name}'"));
                if (d.DataModel is not Core.Protocols.IPlcProgramHost host) return Task.FromResult(Problem($"'{d.Name}' doesn't run a PLC program."));
                var result = host.ImportProgram(string.IsNullOrWhiteSpace(file) ? "program.xef" : file, bytes);
                d.RemoveAllTags();
                foreach (var tag in result.Tags) d.AddTag(tag);
                rt.MarkChanged();
                return Task.FromResult(Ok(new PlcImportDto { Summary = result.Summary, TagCount = result.Tags.Count, Warnings = [.. result.Warnings] }));
            });
        });

        api.MapPost("/devices/{name}/program/{action}", (string name, string action) =>
        {
            if (rt.FindDevice(name) is not { } d) return NotFound($"device '{name}'");
            if (d.DataModel is not Core.Protocols.IPlcProgramHost host) return Problem($"'{d.Name}' doesn't run a PLC program.");
            switch (action.ToLowerInvariant())
            {
                case "run": host.Run(); break;
                case "stop": host.Stop(); break;
                case "coldstart": host.ColdStart(); break;
                default: return NotFound($"program action '{action}'");
            }
            return Results.NoContent();
        });

        // ---- Tags ----

        api.MapGet("/devices/{name}/tags", (string name) =>
            rt.FindDevice(name) is { } d ? Ok(d.Tags.Select(t => t.ToDto(d)).ToList()) : NotFound($"device '{name}'"));

        api.MapPost("/devices/{name}/tags", (string name, TagDto body) => Change(rt, () =>
        {
            if (rt.FindDevice(name) is not { } d) return Task.FromResult(NotFound($"device '{name}'"));
            if (string.IsNullOrWhiteSpace(body.Name)) throw new ArgumentException("A tag needs a name.");
            if (d.Tags.Any(t => string.Equals(t.Name, body.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"'{d.Name}' already has a tag named '{body.Name.Trim()}'.");
            if (string.IsNullOrWhiteSpace(body.Address)) body.Address = d.Plugin.DefaultTagAddress(d.Tags.Count + 1);
            var tag = d.AddTag(body.ToNewTag());
            if (body.Value is { Length: > 0 } v) RuntimeDevice.TryWrite(tag, v, out _);
            rt.MarkChanged();
            return Task.FromResult(Ok(tag.ToDto(d)));
        }));

        api.MapPut("/devices/{name}/tags/{tag}", (string name, string tag, TagDto body) => Change(rt, () =>
        {
            if (rt.FindDevice(name) is not { } d) return Task.FromResult(NotFound($"device '{name}'"));
            if (d.Tags.FirstOrDefault(t => string.Equals(t.Name, tag, StringComparison.OrdinalIgnoreCase)) is not { } t)
                return Task.FromResult(NotFound($"tag '{tag}' on '{name}'"));
            var newName = string.IsNullOrWhiteSpace(body.Name) ? t.Name : body.Name.Trim();
            if (d.Tags.Any(o => !ReferenceEquals(o, t) && string.Equals(o.Name, newName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"'{d.Name}' already has a tag named '{newName}'.");
            var model = body.ToNewTag();
            d.UpdateTag(t, newName, model.Address, model.DataType, model.WordOrder, model.Description, model.Writable, model.Simulation);
            rt.MarkChanged();
            return Task.FromResult(Ok(t.ToDto(d)));
        }));

        api.MapDelete("/devices/{name}/tags/{tag}", (string name, string tag) => Change(rt, () =>
        {
            if (rt.FindDevice(name) is not { } d) return Task.FromResult(NotFound($"device '{name}'"));
            if (d.Tags.FirstOrDefault(t => string.Equals(t.Name, tag, StringComparison.OrdinalIgnoreCase)) is not { } t)
                return Task.FromResult(NotFound($"tag '{tag}' on '{name}'"));
            d.RemoveTag(t);
            rt.MarkChanged();
            return Task.FromResult(Results.NoContent());
        }));

        api.MapPut("/devices/{name}/tags/{tag}/value", (string name, string tag, TagValueDto body) =>
        {
            if (rt.FindDevice(name) is not { } d) return NotFound($"device '{name}'");
            if ((d.FindTag(tag) ?? d.FindTag(Uri.UnescapeDataString(tag))) is not { } t) return NotFound($"tag '{tag}' on '{name}'");
            return RuntimeDevice.TryWrite(t, body.Value, out var error) ? Ok(t.ToDto(d)) : Problem(error!);
        });

        // ---- Client sessions ----

        api.MapPost("/clients/{id}/start", (string id) => Change(rt, () =>
        {
            if ((rt.FindClient(id) ?? rt.FindClient(Uri.UnescapeDataString(id))) is not { } client) return Task.FromResult(NotFound($"client '{id}'"));
            client.Start();
            return Task.FromResult(Results.NoContent());
        }));
        api.MapPost("/clients/{id}/stop", (string id) => Change(rt, async () =>
        {
            if ((rt.FindClient(id) ?? rt.FindClient(Uri.UnescapeDataString(id))) is not { } client) return NotFound($"client '{id}'");
            await client.StopAsync();
            return Results.NoContent();
        }));
        api.MapPost("/clients/{id}/read", (string id, CancellationToken ct) => Change(rt, async () =>
        {
            if ((rt.FindClient(id) ?? rt.FindClient(Uri.UnescapeDataString(id))) is not { } client) return NotFound($"client '{id}'");
            await client.ReadAsync(ct);
            rt.SynchronizeClientBindings();
            return Results.NoContent();
        }));
        api.MapGet("/clients/{id}/browse", (string id, CancellationToken ct) => Change(rt, async () =>
        {
            if ((rt.FindClient(id) ?? rt.FindClient(Uri.UnescapeDataString(id))) is not { } client) return NotFound($"client '{id}'");
            var tags = await client.BrowseAsync(ct);
            return Ok(tags.Select(t => new ClientBrowseTagDto { Name = t.Name, Address = t.Address, DataType = t.DataType.ToString(), Writable = t.Writable }).ToList());
        }));
        api.MapPut("/clients/{id}/tags/{tagId}/value", (string id, string tagId, TagValueDto body, CancellationToken ct) => Change(rt, async () =>
        {
            if ((rt.FindClient(id) ?? rt.FindClient(Uri.UnescapeDataString(id))) is not { } client) return NotFound($"client '{id}'");
            if ((client.Tags.FirstOrDefault(t => t.Id == tagId) ?? client.Tags.FirstOrDefault(t => t.Id == Uri.UnescapeDataString(tagId))) is not { } tag) return NotFound($"client tag '{tagId}'");
            tag.RequestWrite(body.Value);
            await client.ReadAsync(ct);
            rt.SynchronizeClientBindings();
            return tag.Error is { } error ? Problem(error) : Results.NoContent();
        }));
        api.MapGet("/clients/{id}/log", (string id, long? after) =>
        {
            if ((rt.FindClient(id) ?? rt.FindClient(Uri.UnescapeDataString(id))) is not { } client) return NotFound($"client '{id}'");
            var buffer = ClientLogs.GetValue(client, _ => new LogBuffer());
            buffer.DrainFrom(client.TrafficLog);
            return Ok(buffer.Since(after ?? 0).Select(e => new LogEntryDto
            {
                Seq = e.Seq,
                Timestamp = e.Entry.Timestamp,
                Direction = e.Entry.Direction.ToString(),
                Remote = e.Entry.Remote,
                Summary = e.Entry.Summary,
            }).ToList());
        });
        // ---- Network links ----

        api.MapGet("/links", () => Ok(rt.Links.Select(l => l.ToDto()).ToList()));

        api.MapPost("/links/{name}/start", (string name) => Change(rt, () =>
        {
            if (rt.FindLink(name) is not { } l) return Task.FromResult(NotFound($"link '{name}'"));
            rt.Tags.Refresh(rt.Devices);
            l.Start();
            return Task.FromResult(Ok(l.ToDto()));
        }));

        api.MapPost("/links/{name}/stop", (string name) => Change(rt, async () =>
        {
            if (rt.FindLink(name) is not { } l) return NotFound($"link '{name}'");
            await l.StopAsync();
            return Ok(l.ToDto());
        }));

        // ---- Logic ----

        api.MapPost("/logic/run", async () => { await rt.RunLogicAsync(); return Results.NoContent(); });
        api.MapPost("/logic/stop", async () => { await rt.StopLogicAsync(); return Results.NoContent(); });

        api.MapGet("/logic/stats", () =>
        {
            var s = rt.LogicStatistics;
            return Ok(new LogicStatsDto { Running = rt.LogicRunning, ScanMs = s.ScanMs, Cycles = s.Cycles, Overruns = s.Overruns, LastCycleMs = s.LastCycleMs, MaxCycleMs = s.MaxCycleMs });
        });

        api.MapPut("/logic/scan-rate", (LogicScanRateDto body) => Change(rt, async () =>
        {
            if (body.ScanMs < LogicSetup.MinScanMs || body.ScanMs > LogicSetup.MaxScanMs)
                return Problem($"scanMs must be between {LogicSetup.MinScanMs} and {LogicSetup.MaxScanMs}.");
            await rt.SetLogicScanMsAsync(body.ScanMs);
            return Results.NoContent();
        }));

        // Programs and instances as files: ?format=json (default, programs and instances),
        // csv (programs) or instances-csv (instances). ?program=name limits the export to one program.
        api.MapGet("/logic/export", (string? format, string? program) =>
        {
            var programs = rt.LogicPrograms.Where(p => program == null || string.Equals(p.Name, program, StringComparison.OrdinalIgnoreCase)).ToList();
            if (program != null && programs.Count == 0) return NotFound($"logic program '{program}'");
            var instances = rt.LogicInstances;
            var bytes = (format ?? "json").ToLowerInvariant() switch
            {
                "json" => System.Text.Encoding.UTF8.GetBytes(LogicExchange.ToJson(LogicExchange.Package(programs, instances))),
                "csv" => System.Text.Encoding.UTF8.GetBytes(LogicExchange.ToProgramCsv(programs)),
                "instances-csv" => System.Text.Encoding.UTF8.GetBytes(LogicExchange.ToInstanceCsv(programs, instances)),
                _ => null,
            };
            if (bytes == null) return Problem("format must be json, csv or instances-csv.");
            bool json = (format ?? "json").Equals("json", StringComparison.OrdinalIgnoreCase);
            return Results.File(bytes, json ? "application/json" : "text/csv", json ? "logic.json" : format!.ToLowerInvariant() == "csv" ? "logic-programs.csv" : "logic-instances.csv");
        });

        // The body is a logic JSON file or either CSV layout, told apart by its content.
        api.MapPost("/logic/import", async (HttpRequest request) =>
        {
            using var reader = new StreamReader(request.Body);
            var text = await reader.ReadToEndAsync();
            LogicPackage package;
            try
            {
                var trimmed = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
                package = trimmed.StartsWith('{') || trimmed.StartsWith('[') ? LogicExchange.FromJson(text) : LogicExchange.FromCsv(text);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or FormatException)
            {
                return Problem($"That isn't a logic file: {ex.Message}");
            }
            var result = await rt.ImportLogicAsync(package);
            return Ok(new LogicImportResultDto
            {
                ProgramsAdded = result.ProgramsAdded, ProgramsReplaced = result.ProgramsReplaced,
                InstancesAdded = result.InstancesAdded, InstancesUpdated = result.InstancesUpdated, Warnings = result.Warnings.ToList(),
            });
        });
    }
}
