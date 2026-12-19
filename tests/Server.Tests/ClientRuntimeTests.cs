using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using ProtoSim.Core.Data;
using ProtoSim.Core.Logic;
using ProtoSim.Core.Network;
using ProtoSim.Core.Project;
using ProtoSim.Core.Protocols;
using ProtoSim.Remote.Contracts;
using ProtoSim.Runtime;

namespace ProtoSim.Server.Tests;

public sealed class ClientRuntimeTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Environment.CurrentDirectory, "session-state", "client-test-" + Guid.NewGuid().ToString("N"));
    private string ProjectPath => Path.Combine(_dir, "project.psim");
    private SimulatorRuntime NewRuntime() => new(BuiltInPlugins.CreateCatalog(null, out _), ProjectPath, _dir);

    public ValueTask InitializeAsync() { Directory.CreateDirectory(_dir); return ValueTask.CompletedTask; }
    public ValueTask DisposeAsync() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); return ValueTask.CompletedTask; }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static ProjectDocument Project(int port, string clientId = "client", string tagId = "remote") => new()
    {
        Devices =
        [
            new DeviceDocument
            {
                PluginId = "modbus-tcp", Name = "Source", AutoStart = true,
                Settings = JsonSerializer.SerializeToElement(new { port, bindAddress = "127.0.0.1" }, ProjectSerializer.Options),
                Tags = [new TagDocument { Name = "Value", Address = "HR:1", DataType = TagDataType.UInt16, Writable = true, Value = "123" }],
            },
            new DeviceDocument
            {
                PluginId = "modbus-tcp", Name = "Target",
                Settings = JsonSerializer.SerializeToElement(new { port = FreePort(), bindAddress = "127.0.0.1" }, ProjectSerializer.Options),
                Tags = [new TagDocument { Name = "Mirror", Address = "HR:2", DataType = TagDataType.UInt16, Writable = true, ClientId = clientId, ClientTagId = tagId }],
            },
        ],
        Clients =
        [
            new ClientDocument
            {
                Id = clientId, Name = "Poller", PluginId = "modbus-tcp",
                Settings = JsonSerializer.SerializeToElement(new { host = "127.0.0.1", port }, ProjectSerializer.Options),
                Tags = [new ClientTagDocument { Id = tagId, Name = "Value", Address = "HR:1", DataType = TagDataType.UInt16, Writable = true }],
            },
        ],
    };

    [Fact]
    public async Task Manual_read_and_two_way_binding_work_while_client_stopped_and_survive_save()
    {
        await using (var rt = NewRuntime())
        {
            await rt.ReplaceAsync(Project(FreePort()));
            var client = Assert.Single(rt.Clients);
            var target = rt.Devices[1].Tags[0];
            Assert.False(target.CanEditValue);
            Assert.False(RuntimeDevice.TryWrite(target, "9", out _));
            await client.ReadAsync(TestContext.Current.CancellationToken);
            await rt.Locked(() => { rt.SynchronizeClientBindings(); return true; });
            Assert.False(client.IsRunning);
            Assert.Equal("123", RuntimeDevice.ReadText(target));
            Assert.True(target.SourceWritable);
            Assert.Null(target.SourceError);
            Assert.True(RuntimeDevice.TryWrite(target, "456", out _));
            await rt.Locked(() => { rt.SynchronizeClientBindings(); return true; });
            await client.ReadAsync(TestContext.Current.CancellationToken);
            Assert.Equal("456", RuntimeDevice.ReadText(rt.Devices[0].Tags[0]));
            await rt.SaveAsync();
        }
        await using (var rt = NewRuntime())
        {
            await rt.OpenAsync();
            Assert.Equal("client", Assert.Single(rt.Clients).Id);
            Assert.Equal("remote", rt.Devices[1].Tags[0].ClientTagId);
            Assert.Empty((await rt.ToDocumentAsync()).Links);
        }
    }

    [Fact]
    public async Task Modbus_endpoint_writes_reach_source_and_source_access_controls_real_writes()
    {
        await using var rt = NewRuntime();
        var doc = Project(FreePort());
        doc.Devices[1].AutoStart = true;
        await rt.ReplaceAsync(doc);
        var client = Assert.Single(rt.Clients);
        var target = rt.Devices[1];
        var sourceTag = Assert.Single(client.Tags);
        await client.ReadAsync(TestContext.Current.CancellationToken);
        await rt.Locked(() => { rt.SynchronizeClientBindings(); return true; });
        Assert.True(target.IsRunning, target.LastError);

        var plugin = rt.Catalog.Find("modbus-tcp")!;
        await using var probe = new ClientSession(plugin, "probe", "probe", plugin.CreateClientSettingsFor(target.Settings));
        var probeTag = probe.AddTag(new ClientTagDocument { Address = "HR:2", DataType = TagDataType.UInt16, Writable = true });
        await probe.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal("123", probeTag.ValueText);
        probeTag.RequestWrite("456");
        await probe.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Null(probeTag.Error);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (RuntimeDevice.ReadText(rt.Devices[0].Tags[0]) != "456" && DateTime.UtcNow < deadline)
            await Task.Delay(25, TestContext.Current.CancellationToken);
        Assert.Equal("456", RuntimeDevice.ReadText(rt.Devices[0].Tags[0]));
        Assert.False(client.IsRunning);

        sourceTag.DeclaredWritable = false;
        await client.ReadAsync(TestContext.Current.CancellationToken);
        await rt.Locked(() => { rt.SynchronizeClientBindings(); return true; });
        var state = State.Build(rt, null, 0).Devices.Single(d => d.Name == "Target").Tags[0];
        Assert.False(state.SourceWritable);
        Assert.Null(state.SourceError);
        probeTag.RequestWrite("999");
        await probe.ReadAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(probeTag.Error);
        Assert.Equal("456", RuntimeDevice.ReadText(rt.Devices[0].Tags[0]));
        Assert.Equal("456", RuntimeDevice.ReadText(target.Tags[0]));

        await rt.Devices[0].StopAsync();
        await client.ReadAsync(TestContext.Current.CancellationToken);
        await rt.Locked(() => { rt.SynchronizeClientBindings(); return true; });
        state = State.Build(rt, null, 0).Devices.Single(d => d.Name == "Target").Tags[0];
        Assert.False(state.SourceWritable);
        Assert.NotNull(state.SourceError);
        Assert.Equal(sourceTag.Error, state.SourceError);
    }

    [Fact]
    public async Task Applying_reuses_unchanged_clients_replaces_changed_and_preserves_unknown()
    {
        await using var rt = NewRuntime();
        var doc = Project(FreePort());
        doc.Clients[0].AutoPoll = true;
        doc.Clients[0].Group = "Production";
        doc.Clients.Insert(0, new ClientDocument { Id = "unknown", PluginId = "missing-plugin", Name = "Keep" });
        await rt.ReplaceAsync(doc);
        var original = Assert.Single(rt.Clients);
        Assert.True(original.IsRunning);
        var roundTrip = await rt.ToDocumentAsync();
        Assert.Equal(["unknown", "client"], roundTrip.Clients.Select(c => c.Id));
        roundTrip.Clients.Reverse();
        await rt.ApplyAsync(roundTrip);
        Assert.Same(original, Assert.Single(rt.Clients));
        Assert.Equal(["client", "unknown"], (await rt.ToDocumentAsync()).Clients.Select(c => c.Id));
        Assert.Equal("Production", original.Group);
        roundTrip.Clients.Single(c => c.Id == original.Id).Group = "Utilities";
        await rt.ApplyAsync(roundTrip);
        Assert.Same(original, Assert.Single(rt.Clients));
        Assert.Equal("Utilities", original.Group);
        Assert.Equal("Utilities", (await rt.ToDocumentAsync()).Clients.Single(c => c.Id == original.Id).Group);
        roundTrip.Clients.Single(c => c.Id == original.Id).PollIntervalMs = 321;
        await rt.ApplyAsync(roundTrip);
        var changed = Assert.Single(rt.Clients);
        Assert.NotSame(original, changed);
        Assert.False(original.IsRunning);
        Assert.True(changed.IsRunning);
        await rt.ApplyAsync(new ProjectDocument());
        Assert.False(changed.IsRunning);
        Assert.Empty(rt.Clients);
    }

    [Fact]
    public async Task Logic_directory_reads_and_writes_client_tags_after_project_reload_and_rename()
    {
        var doc = Project(FreePort());
        doc.Clients[0].Group = "Plant";
        string reference;
        await using (var rt = NewRuntime())
        {
            await rt.ReplaceAsync(doc);
            var client = Assert.Single(rt.Clients);
            var tag = Assert.Single(client.Tags);
            reference = ClientLogicTags.Reference(client, tag);
            Assert.Contains(reference, rt.Tags.References);
            Assert.Same(rt.Devices[0].Tags[0], rt.Tags.Find("Source/Value"));
            await client.ReadAsync(TestContext.Current.CancellationToken);
            var program = new LogicProgram
            {
                Blocks =
                [
                    new LogicBlock { Id = "read", Type = "TAG_IN", Params = { ["Tag"] = reference } },
                    new LogicBlock { Id = "constant", Type = "CONST", Params = { ["Value"] = "321" } },
                    new LogicBlock { Id = "write", Type = "TAG_OUT", Params = { ["Tag"] = reference } },
                ],
                Wires = [new LogicWire { FromBlock = "constant", FromPort = "Out", ToBlock = "write", ToPort = "In" }],
            };
            using var compiled = CompiledProgram.Compile(program);
            compiled.Scan(rt.Tags);
            Assert.Equal(123, compiled.Snapshot.Blocks["read"].Outputs[0]);
            Assert.Null(compiled.Snapshot.Blocks["write"].Error);
            await client.ReadAsync(TestContext.Current.CancellationToken);
            Assert.Equal("321", RuntimeDevice.ReadText(rt.Devices[0].Tags[0]));
            doc = await rt.ToDocumentAsync();
            doc.Clients[0].Name = "Renamed client";
            doc.Clients[0].Tags[0].Name = "Renamed tag";
            program.Blocks.Single(b => b.Id == "constant").Params["Value"] = "654";
            var instance = new LogicInstance { ProgramId = program.Id };
            doc.Logic = [program];
            doc.LogicInstances = [instance];
            await rt.ApplyAsync(doc);
            Assert.NotNull(rt.Tags.Find(reference));
            await Assert.Single(rt.Clients).ReadAsync(TestContext.Current.CancellationToken);
            await rt.RunLogicAsync();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (RuntimeDevice.ReadText(rt.Devices[0].Tags[0]) != "654" && DateTime.UtcNow < deadline)
                await Task.Delay(25, TestContext.Current.CancellationToken);
            Assert.Equal("654", RuntimeDevice.ReadText(rt.Devices[0].Tags[0]));
            Assert.Null(rt.LogicSnapshot(instance.Id)!.Blocks["write"].Error);
            await rt.StopLogicAsync();
            await rt.SaveAsync();
        }
        await using (var rt = NewRuntime())
        {
            await rt.OpenAsync();
            Assert.Equal("Plant", Assert.Single(rt.Clients).Group);
            Assert.NotNull(rt.Tags.Find(reference));
            Assert.Contains("Renamed client/Renamed tag", Assert.Single(rt.Tags.References, r => r.StartsWith("@client/")));
        }
    }

    [Fact]
    public async Task Legacy_links_migrate_to_client_tables_and_endpoint_references()
    {
        await using var rt = NewRuntime();
        var doc = Project(FreePort());
        var original = doc.Clients[0];
        doc.Clients.Clear();
        doc.Devices[1].Tags[0].ClientId = null;
        doc.Devices[1].Tags[0].ClientTagId = null;
        doc.Links.Add(new LinkDocument
        {
            Name = "Old", PluginId = "modbus-tcp", Settings = original.Settings,
            Points = [new LinkPointDocument { Source = "HR:1", Target = "Target/Mirror", DataType = TagDataType.UInt16, Direction = LinkDirection.ReadWrite }],
        });
        await rt.ReplaceAsync(doc);
        var client = Assert.Single(rt.Clients);
        Assert.Empty(rt.Links);
        Assert.Equal(client.Id, rt.Devices[1].Tags[0].ClientId);
        Assert.Equal(Assert.Single(client.Tags).Id, rt.Devices[1].Tags[0].ClientTagId);
        await client.ReadAsync(TestContext.Current.CancellationToken);
        await rt.Locked(() => { rt.SynchronizeClientBindings(); return true; });
        Assert.Equal("123", RuntimeDevice.ReadText(rt.Devices[1].Tags[0]));
        var saved = await rt.ToDocumentAsync();
        Assert.Empty(saved.Links);
        Assert.Single(saved.Clients);
    }

    [Fact]
    public async Task Headless_api_reads_writes_and_reports_source_access()
    {
        await using var rt = NewRuntime();
        await rt.ReplaceAsync(Project(FreePort(), "client/one", "tag/one"));
        var builder = WebApplication.CreateSlimBuilder();
        int port = FreePort();
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        await using var app = builder.Build();
        Api.Map(app, rt, new ServerConfig());
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var remote = new RemoteClient(new Uri($"http://127.0.0.1:{port}/"), "test", null);
        try
        {
            Assert.Equal(1, (await remote.GetInfoAsync(TestContext.Current.CancellationToken)).Clients);
            await remote.ReadClientAsync("client/one");
            var state = await remote.GetStateAsync(null, 0, TestContext.Current.CancellationToken);
            Assert.Equal("123", Assert.Single(Assert.Single(state.Clients).Tags).Value);
            var target = state.Devices.Single(d => d.Name == "Target").Tags[0];
            Assert.True(target.SourceWritable);
            Assert.Null(target.SourceError);
            await remote.WriteClientTagAsync("client/one", "tag/one", "789");
            Assert.False(Assert.Single(rt.Clients).IsRunning);
            Assert.Equal("789", RuntimeDevice.ReadText(rt.Devices[0].Tags[0]));
            Assert.Equal("789", RuntimeDevice.ReadText(rt.Devices[1].Tags[0]));
            var error = await Assert.ThrowsAsync<RemoteApiException>(() => remote.BrowseClientAsync("client/one"));
            Assert.Equal(HttpStatusCode.BadRequest, error.Status);
            await remote.StartClientAsync("client/one");
            Assert.True(Assert.Single(rt.Clients).IsRunning);
            await remote.StopClientAsync("client/one");
            Assert.False(Assert.Single(rt.Clients).IsRunning);
            await rt.Devices[0].StopAsync();
            error = await Assert.ThrowsAsync<RemoteApiException>(() => remote.WriteClientTagAsync("client/one", "tag/one", "999"));
            Assert.Equal(HttpStatusCode.BadRequest, error.Status);
            state = await remote.GetStateAsync(null, 0, TestContext.Current.CancellationToken);
            target = state.Devices.Single(d => d.Name == "Target").Tags[0];
            Assert.False(target.SourceWritable);
            Assert.NotNull(target.SourceError);
            Assert.Equal(target.SourceError, Assert.Single(Assert.Single(state.Clients).Tags).Error);
        }
        finally { await app.StopAsync(TestContext.Current.CancellationToken); }
    }
}
