using System.Text.Json;
using ProtoSim.Core.Project;
using ProtoSim.Core.Simulation;
using ProtoSim.Runtime;

namespace ProtoSim.Server.Tests;

public sealed class RuntimeTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "protosim-runtime-" + Guid.NewGuid().ToString("N"));
    private string ProjectPath => Path.Combine(_dir, "project.psim");

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    private SimulatorRuntime NewRuntime() => new(BuiltInPlugins.CreateCatalog(null, out _), ProjectPath, _dir) { AutoSaveDelay = TimeSpan.Zero };

    [Fact]
    public async Task Added_devices_and_tag_changes_are_saved_and_reopened()
    {
        await using (var rt = NewRuntime())
        {
            var plugin = rt.Catalog.Find("modbus-tcp")!;
            await rt.Locked(() =>
            {
                var d = rt.AddDevice(plugin, "Pump station", sampleTags: false);
                var tag = d.AddTag(new SimTag { Name = "Speed", Address = "HR:5", Simulation = new SimulationSettings { Kind = SimulationKind.None } });
                Assert.True(RuntimeDevice.TryWrite(tag, "1234", out _));
                rt.MarkChanged();
                return true;
            });
            await rt.SaveAsync();
        }

        Assert.True(File.Exists(ProjectPath));
        await using (var rt = NewRuntime())
        {
            await rt.OpenAsync();
            var d = Assert.Single(rt.Devices);
            Assert.Equal("Pump station", d.Name);
            var tag = Assert.Single(d.Tags);
            Assert.Equal("1234", RuntimeDevice.ReadText(tag));
            Assert.NotNull(rt.Tags.Find("Pump station/Speed"));
            Assert.NotNull(rt.Tags.Find("Pump station/HR:5"));
        }
    }

    [Fact]
    public async Task Lookup_tables_set_string_tags_and_are_saved_with_the_project()
    {
        await using (var rt = NewRuntime())
        {
            var doc = new ProjectDocument
            {
                Devices = [new DeviceDocument { PluginId = "opc-ua", Name = "Plant", Tags =
                [
                    new TagDocument { Name = "PMP-01.CND2.DESC", Address = "PMP-01/CND2", DataType = Core.Data.TagDataType.String, Writable = true, Value = "old" },
                    new TagDocument { Name = "Message", Address = "Message", DataType = Core.Data.TagDataType.String, Value = "free text" },
                ] }],
                LookupTables = [new Core.Lookups.LookupTable { Name = "Conditions", Patterns = ["PMP-xx.CNDx.DESC"], FirstNumber = 0, Values = ["Normal", "High pressure", "Low flow"] }],
            };
            await rt.ApplyAsync(doc);
            var tags = Assert.Single(rt.Devices).Tags;
            Assert.Equal("Low flow", RuntimeDevice.ReadText(tags[0]));
            Assert.Equal("free text", RuntimeDevice.ReadText(tags[1]));
            Assert.False(RuntimeDevice.TryWrite(tags[0], "x", out var error));
            Assert.Equal("Set by the lookup table 'Conditions'.", error);
            Assert.True(RuntimeDevice.TryWrite(tags[1], "x", out _));

            doc.LookupTables[0].Values[2] = "No flow";
            await rt.ApplyAsync(doc);
            Assert.Equal("No flow", RuntimeDevice.ReadText(rt.Devices[0].Tags[0]));
            await rt.SaveAsync();
        }
        await using (var rt = NewRuntime())
        {
            await rt.OpenAsync();
            Assert.Equal("Conditions", Assert.Single((await rt.ToDocumentAsync()).LookupTables).Name);
            Assert.False(rt.Devices[0].Tags[0].CanEditValue);
        }
    }

    [Fact]
    public async Task Changing_a_tag_to_string_stops_its_simulation_and_changing_it_back_keeps_the_new_settings()
    {
        await using var rt = NewRuntime();
        await rt.Locked(() =>
        {
            var d = rt.AddDevice(rt.Catalog.Find("opc-ua")!, "Controller", sampleTags: false);
            var tag = d.AddTag(new SimTag { Name = "Status", Address = "Plant/Status", DataType = Core.Data.TagDataType.Float64 });
            RuntimeDevice.TryWrite(tag, "61.5", out _);
            void Update(Core.Data.TagDataType type) => d.UpdateTag(tag, tag.Name, tag.Address, type, tag.WordOrder, "", false,
                new SimulationSettings { Enabled = true, Kind = SimulationKind.Ramp });

            Update(Core.Data.TagDataType.String);
            Assert.False(tag.Simulation.Enabled);
            Assert.Equal(SimulationKind.None, tag.Simulation.Kind);
            Assert.Equal("", RuntimeDevice.ReadText(tag)); // no leftover simulated number

            Update(Core.Data.TagDataType.Float64);
            Assert.True(tag.IsSimulated);
            Assert.Equal(SimulationKind.Ramp, tag.Simulation.Kind);
            return true;
        });
    }

    [Fact]
    public async Task Equipment_model_and_dashboards_are_kept_applied_and_saved()
    {
        var node = new Core.Equipment.EquipmentNode
        {
            Name = "Pump 1",
            Tags = [new() { Reference = "Pump station/Run" }, new() { Reference = "Pump station/Speed", Direction = Core.Equipment.EquipmentTagDirection.Output }],
            Children = [new() { Name = "Motor", Tags = [new() { Reference = "Pump station/Current", Label = "Amps" }] }],
        };
        var program = new Core.Logic.LogicProgram { Name = "Pump control", Parameters = [new() { Name = "Run" }] };
        var instance = new Core.Logic.LogicInstance { Name = "Pump 1", ProgramId = program.Id, Arguments = { ["Run"] = "Pump station/Run" } };
        node.Logic = [instance.Id];
        var doc = new ProjectDocument
        {
            Logic = [program],
            LogicInstances = [instance],
            Equipment = [node],
            Dashboards = [new() { Name = "Main", Panels = [new() { NodeId = node.Id }] }],
        };
        await using (var rt = NewRuntime())
        {
            await rt.ApplyAsync(doc);
            var applied = await rt.ToDocumentAsync();
            Assert.Equal(JsonSerializer.Serialize(doc.Equipment, ProjectSerializer.Options), JsonSerializer.Serialize(applied.Equipment, ProjectSerializer.Options));
            Assert.Equal(node.Id, Assert.Single(Assert.Single(applied.Dashboards).Panels).NodeId);
            await rt.SaveAsync();
        }
        await using (var rt = NewRuntime())
        {
            await rt.OpenAsync();
            var reopened = await rt.ToDocumentAsync();
            var n = Assert.Single(reopened.Equipment);
            Assert.Equal("Motor", Assert.Single(n.Children).Name);
            Assert.Equal(Core.Equipment.EquipmentTagDirection.Output, n.Tags[1].Direction);
            Assert.Equal("Main", Assert.Single(reopened.Dashboards).Name);
            Assert.Equal(instance.Id, Assert.Single(n.Logic));

            // Logic deleted in the designer is dropped from the node.
            reopened.LogicInstances.Clear();
            await rt.ApplyAsync(reopened);
            Assert.Empty(Assert.Single((await rt.ToDocumentAsync()).Equipment).Logic);
        }
    }

    [Fact]
    public async Task Auto_start_devices_start_when_the_project_opens()
    {
        var doc = new ProjectDocument
        {
            Devices =
            [
                new DeviceDocument
                {
                    PluginId = "modbus-tcp",
                    Name = "Auto",
                    AutoStart = true,
                    Settings = JsonSerializer.SerializeToElement(new { port = FreePort(), bindAddress = "127.0.0.1" }, ProjectSerializer.Options),
                },
            ],
        };
        await using var rt = NewRuntime();
        await rt.ReplaceAsync(doc);
        var d = Assert.Single(rt.Devices);
        Assert.True(d.IsRunning, d.LastError);
        Assert.True(File.Exists(ProjectPath));
        await d.StopAsync();
        Assert.False(d.IsRunning);
    }

    [Fact]
    public async Task Unknown_protocols_are_skipped_with_a_warning()
    {
        await using var rt = NewRuntime();
        await rt.ReplaceAsync(new ProjectDocument { Devices = [new DeviceDocument { PluginId = "no-such-protocol", Name = "X" }] });
        Assert.Empty(rt.Devices);
        Assert.Contains(rt.Warnings, w => w.Contains("no-such-protocol"));
    }

    [Fact]
    public async Task Changing_settings_needs_a_stopped_device_and_keeps_tag_values()
    {
        await using var rt = NewRuntime();
        var plugin = rt.Catalog.Find("modbus-tcp")!;
        var d = await rt.Locked(() => rt.AddDevice(plugin, "D", sampleTags: false));
        var tag = d.AddTag(new SimTag { Name = "T", Address = "HR:1", Simulation = new SimulationSettings { Kind = SimulationKind.None } });
        RuntimeDevice.TryWrite(tag, "77", out _);

        var settings = Api.MergeSettings(d.Settings, JsonDocument.Parse($"{{\"Port\": {FreePort()}, \"bindAddress\": \"127.0.0.1\"}}").RootElement, plugin.ServerSettingsType)!;
        d.UpdateSettings(settings, null);
        Assert.Equal("77", RuntimeDevice.ReadText(tag));

        await d.StartAsync();
        Assert.True(d.IsRunning, d.LastError);
        Assert.Throws<InvalidOperationException>(() => d.UpdateSettings(settings, null));
        await d.StopAsync();
    }

    [Fact]
    public void Merge_settings_keeps_properties_that_were_not_sent()
    {
        var plugin = BuiltInPlugins.CreateCatalog(null, out _).Find("modbus-tcp")!;
        var current = plugin.CreateServerSettings([]);
        var merged = Api.MergeSettings(current, JsonDocument.Parse("{\"port\": 1502}").RootElement, plugin.ServerSettingsType)!;
        var before = ProjectSerializer.ToElement(current);
        var after = ProjectSerializer.ToElement(merged);
        Assert.Equal(1502, after.GetProperty("port").GetInt32());
        Assert.Equal(before.GetProperty("unitIds").GetString(), after.GetProperty("unitIds").GetString());
    }

    private static DeviceDocument ModbusDevice(string name, int port, params TagDocument[] tags) => new()
    {
        PluginId = "modbus-tcp",
        Name = name,
        Settings = JsonSerializer.SerializeToElement(new { port, bindAddress = "127.0.0.1" }, ProjectSerializer.Options),
        Tags = [.. tags],
    };

    private static TagDocument Tag(string name, string address, string? value = null) =>
        new() { Name = name, Address = address, DataType = Core.Data.TagDataType.UInt16, Simulation = new SimulationSettings { Kind = SimulationKind.None }, Value = value };

    [Fact]
    public async Task Applying_an_edit_keeps_unchanged_devices_running_with_their_values()
    {
        await using var rt = NewRuntime();
        await rt.ReplaceAsync(new ProjectDocument { Devices = [ModbusDevice("A", FreePort(), Tag("T", "HR:1", "5"))] });
        var a = Assert.Single(rt.Devices);
        await a.StartAsync();
        Assert.True(a.IsRunning, a.LastError);
        RuntimeDevice.TryWrite(a.Tags[0], "99", out _);
        long before = rt.Revision;

        // The app sends its whole project: same device with a new tag added, plus a second device.
        var doc = await rt.ToDocumentAsync();
        doc.Devices[0].Tags.Add(Tag("New", "HR:7", "12"));
        doc.Devices.Add(ModbusDevice("B", FreePort(), Tag("X", "HR:0", "3")));
        await rt.ApplyAsync(doc);

        Assert.Same(a, rt.Devices[0]);
        Assert.True(a.IsRunning);
        Assert.Equal(["T", "New"], a.Tags.Select(t => t.Name));
        Assert.Equal("99", RuntimeDevice.ReadText(a.Tags[0]));
        Assert.Equal("12", RuntimeDevice.ReadText(a.Tags[1]));
        Assert.Equal("3", RuntimeDevice.ReadText(rt.Devices[1].Tags[0]));
        Assert.True(rt.Revision > before);
        await a.StopAsync();
    }

    [Fact]
    public async Task Applying_new_settings_restarts_a_running_device_and_removed_items_go_away()
    {
        await using var rt = NewRuntime();
        await rt.ReplaceAsync(new ProjectDocument { Devices = [ModbusDevice("A", FreePort(), Tag("T", "HR:1", "5"), Tag("Gone", "HR:2"))] });
        var a = rt.Devices[0];
        await a.StartAsync();

        int port = FreePort();
        var doc = await rt.ToDocumentAsync();
        doc.Devices[0].Settings = JsonSerializer.SerializeToElement(new { port, bindAddress = "127.0.0.1" }, ProjectSerializer.Options);
        doc.Devices[0].Tags.RemoveAt(1);
        await rt.ApplyAsync(doc);

        Assert.Same(a, rt.Devices[0]);
        Assert.True(a.IsRunning, a.LastError);
        Assert.Equal(port, ProjectSerializer.ToElement(a.Settings).GetProperty("port").GetInt32());
        Assert.Equal("5", RuntimeDevice.ReadText(Assert.Single(a.Tags)));
        using (var tcp = new System.Net.Sockets.TcpClient()) await tcp.ConnectAsync(System.Net.IPAddress.Loopback, port);

        await rt.ApplyAsync(new ProjectDocument());
        Assert.Empty(rt.Devices);
    }

    [Fact]
    public async Task Legacy_client_definitions_are_preserved_and_executed()
    {
        var plugin = BuiltInPlugins.CreateCatalog(null, out _).Find("modbus-tcp")!;
        var client = new ClientDocument
        {
            PluginId = "modbus-tcp", Name = "Legacy poller",
            Settings = ProjectSerializer.ToElement(plugin.CreateClientSettings()),
            Request = ProjectSerializer.ToElement(plugin.CreateClientRequest()),
            PollIntervalMs = 1000, AutoPoll = true,
        };
        await using (var rt = NewRuntime())
        {
            await rt.ReplaceAsync(new ProjectDocument { Clients = [client] });
            var session = Assert.Single(rt.Clients);
            Assert.True(session.IsRunning);
            var loaded = await rt.ToDocumentAsync();
            Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(client.Request!.Value.GetRawText()), System.Text.Json.Nodes.JsonNode.Parse(Assert.Single(loaded.Clients).Request!.Value.GetRawText())));
            await rt.ApplyAsync(loaded);
            Assert.Same(session, Assert.Single(rt.Clients));
            await rt.SaveAsync();
        }
        await using (var rt = NewRuntime())
        {
            await rt.OpenAsync();
            Assert.True(Assert.Single(rt.Clients).IsRunning);
            await rt.ApplyAsync(new ProjectDocument());
            Assert.Empty(rt.Clients);
        }
    }
    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        int port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    [Fact]
    public async Task Device_group_is_saved_and_reopened()
    {
        await using (var rt = NewRuntime())
        {
            var plugin = rt.Catalog.Find("modbus-tcp")!;
            await rt.Locked(() =>
            {
                rt.AddDevice(plugin, "Pump station", sampleTags: false).Group = "North plant";
                rt.MarkChanged();
                return true;
            });
            await rt.SaveAsync();
        }
        await using (var rt = NewRuntime())
        {
            await rt.OpenAsync();
            Assert.Equal("North plant", Assert.Single(rt.Devices).Group);
        }
    }

    [Fact]
    public async Task Server_replays_a_recording_into_the_device()
    {
        await using var rt = NewRuntime();
        var plugin = rt.Catalog.Find("modbus-tcp")!;
        var device = await rt.Locked(() =>
        {
            var d = rt.AddDevice(plugin, "Pump station", sampleTags: false);
            d.AddTag(new SimTag { Name = "Speed", Address = "HR:5", Simulation = new SimulationSettings { Kind = SimulationKind.None } });
            return d;
        });
        var recording = RecordingCsv.Read(new StringReader("offset_s,tag,value\n0,Speed,10\n0.05,Speed,77\n0.05,Missing,1\n"));

        var missing = device.StartReplay(recording, "test.csv", speed: 1, loop: false);

        Assert.Equal(["Missing"], missing);
        Assert.NotNull(device.Replayer);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (device.Replayer != null && DateTime.UtcNow < deadline) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Null(device.Replayer);
        Assert.Equal("77", RuntimeDevice.ReadText(Assert.Single(device.Tags)));
    }

    [Fact]
    public async Task Server_refuses_a_recording_with_no_matching_tags()
    {
        await using var rt = NewRuntime();
        var plugin = rt.Catalog.Find("modbus-tcp")!;
        var device = await rt.Locked(() => rt.AddDevice(plugin, "Pump station", sampleTags: false));
        var recording = RecordingCsv.Read(new StringReader("offset_s,tag,value\n0,Nope,1\n"));
        Assert.Throws<FormatException>(() => device.StartReplay(recording, "x.csv", 1, false));
        Assert.Null(device.Replayer);
    }

    [Fact]
    public async Task Imported_logic_instances_run_and_are_saved()
    {
        await using (var rt = NewRuntime())
        {
            var plugin = rt.Catalog.Find("modbus-tcp")!;
            await rt.Locked(() =>
            {
                for (int n = 1; n <= 3; n++)
                {
                    var d = rt.AddDevice(plugin, $"Tank {n}", sampleTags: false);
                    d.AddTag(new SimTag { Name = "Level", Address = $"HR:{n}", Simulation = new SimulationSettings { Kind = SimulationKind.None } });
                }
                rt.MarkChanged();
                return true;
            });

            // A program written outside ProtoSim (CSV), then one instance per tank from a spreadsheet.
            const string programCsv = """
                Record,Program,Item,Type,Value,X,Y,Description
                Parameter,Fill,Level,Tag,,,,
                Parameter,Fill,Target,Number,42,,,
                Block,Fill,k,CONST,,0,0
                Setting,Fill,k,Value,{Target}
                Block,Fill,out,TAG_OUT,,200,0
                Setting,Fill,out,Tag,{Level}
                Wire,Fill,k.Out,,out.In
                """;
            var r1 = await rt.ImportLogicAsync(ProtoSim.Core.Logic.LogicExchange.FromCsv(programCsv));
            Assert.Equal(1, r1.ProgramsAdded);
            var r2 = await rt.ImportLogicAsync(ProtoSim.Core.Logic.LogicExchange.FromCsv("""
                Instance,Program,Enabled,Level,Target
                Tank 1,Fill,true,Tank 1/Level,
                Tank 2,Fill,true,Tank 2/Level,7
                Tank 3,Fill,false,Tank 3/Level,9
                """));
            Assert.Equal(3, r2.InstancesAdded);
            Assert.Empty(r2.Warnings);
            await rt.SetLogicScanMsAsync(20);

            await rt.RunLogicAsync();
            await Task.Delay(300, TestContext.Current.CancellationToken);
            await rt.StopLogicAsync();
            Assert.True(rt.LogicStatistics.Cycles > 3);
            Assert.Equal("42", RuntimeDevice.ReadText(rt.Devices[0].Tags[0]));
            Assert.Equal("7", RuntimeDevice.ReadText(rt.Devices[1].Tags[0]));
            Assert.Equal("0", RuntimeDevice.ReadText(rt.Devices[2].Tags[0])); // disabled instance
            await rt.SaveAsync();
        }

        await using (var rt = NewRuntime())
        {
            await rt.OpenAsync();
            Assert.Single(rt.LogicPrograms);
            Assert.Equal(3, rt.LogicInstances.Count);
            Assert.Equal(20, rt.LogicScanMs);
        }
    }
}
