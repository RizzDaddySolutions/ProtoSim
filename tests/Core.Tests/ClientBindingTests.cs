using System.Text.Json;
using ProtoSim.Core.Data;
using ProtoSim.Core.Logic;
using ProtoSim.Core.Network;
using ProtoSim.Core.Project;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;

namespace ProtoSim.Core.Tests;

public sealed class ClientBindingTests
{
    [Fact]
    public async Task ClientReadsRemoteValue_AndCopiesItToEndpoint()
    {
        var plugin = new TestPlugin();
        await using var session = Session(plugin);
        var remote = session.AddTag(new ClientTagDocument { Name = "Remote", Address = "valid", DataType = TagDataType.Int32 });
        await session.ReadAsync(TestContext.Current.CancellationToken);
        var endpoint = Endpoint(session, remote);
        new ClientBindings().Synchronize([endpoint], [session]);
        Assert.Equal(42, endpoint.Binding!.Read());
        Assert.Null(endpoint.SourceError);
        Assert.True(endpoint.CanEditValue);
    }

    [Fact]
    public async Task InvalidAddress_IsAnError_NotAZeroValue()
    {
        await using var session = Session(new TestPlugin());
        var remote = session.AddTag(new ClientTagDocument { Address = "missing", DataType = TagDataType.Int32 });
        await session.ReadAsync(TestContext.Current.CancellationToken);
        Assert.True(remote.HasError);
        Assert.Equal("Illegal data address", remote.Error);
        Assert.Null(remote.Value);
        var endpoint = Endpoint(session, remote);
        endpoint.Binding!.Write(17);
        new ClientBindings().Synchronize([endpoint], [session]);
        Assert.Equal(17, endpoint.Binding.Read());
        Assert.Equal("Illegal data address", endpoint.SourceError);
        Assert.False(endpoint.CanEditValue);
    }

    [Fact]
    public async Task RemoteReadOnlyTag_DisablesEditingAndExternalWrites()
    {
        var plugin = new TestPlugin();
        plugin.Client.Writable = false;
        await using var session = Session(plugin);
        var remote = session.AddTag(new ClientTagDocument { Address = "valid", DataType = TagDataType.Int32, Writable = true });
        await session.ReadAsync(TestContext.Current.CancellationToken);
        var endpoint = Endpoint(session, remote);
        new ClientBindings().Synchronize([endpoint], [session]);
        Assert.False(remote.CanWrite);
        Assert.False(endpoint.CanEditValue);
        Assert.False(endpoint.Binding!.RemoteWritable);
        Assert.Throws<InvalidOperationException>(() => remote.RequestWrite(12));
        Assert.Empty(plugin.Client.Writes);
        remote.DeclaredWritable = true;
        Assert.False(remote.CanWrite);
    }

    [Fact]
    public async Task EndpointEdit_WritesThroughToRemoteTag()
    {
        var plugin = new TestPlugin();
        await using var session = Session(plugin);
        var remote = session.AddTag(new ClientTagDocument { Address = "valid", DataType = TagDataType.Int32 });
        await session.ReadAsync(TestContext.Current.CancellationToken);
        var endpoint = Endpoint(session, remote);
        var bindings = new ClientBindings();
        bindings.Synchronize([endpoint], [session]);
        endpoint.Binding!.Write(73);
        bindings.Synchronize([endpoint], [session]);
        await session.ReadAsync(TestContext.Current.CancellationToken);
        bindings.Synchronize([endpoint], [session]);
        Assert.Equal([73], plugin.Client.Writes);
        Assert.Equal(73, endpoint.Binding.Read());
        Assert.Equal(73, remote.Value);
    }

    [Fact]
    public async Task WriteAccessIsRecheckedBeforeSending()
    {
        var plugin = new TestPlugin();
        await using var session = Session(plugin);
        var remote = session.AddTag(new ClientTagDocument { Address = "valid", DataType = TagDataType.Int32 });
        await session.ReadAsync(TestContext.Current.CancellationToken);
        remote.RequestWrite(7);
        plugin.Client.Writable = false;
        await session.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Empty(plugin.Client.Writes);
        Assert.Equal("The remote tag is read-only.", remote.Error);
    }

    [Fact]
    public async Task BindingPausesSimulation_UntilInternalSourceIsSelected()
    {
        await using var session = Session(new TestPlugin());
        var remote = session.AddTag(new ClientTagDocument { Address = "valid", DataType = TagDataType.Int32 });
        var endpoint = Endpoint(session, remote);
        endpoint.Writable = false;
        endpoint.Simulation = new SimulationSettings { Enabled = true, Kind = SimulationKind.Toggle };
        endpoint.Binding!.Write(9);
        SimulationEngine.Step(endpoint, 1);
        Assert.Equal(9, endpoint.Binding.Read());
        endpoint.ClientId = null;
        endpoint.ClientTagId = null;
        Assert.True(endpoint.CanEditValue);
        SimulationEngine.Step(endpoint, 2);
        Assert.NotEqual(9, endpoint.Binding.Read());
    }

    [Fact]
    public async Task MissingSource_DoesNotFallBackToInternalSimulation()
    {
        await using var session = Session(new TestPlugin());
        var remote = session.AddTag(new ClientTagDocument { Address = "valid" });
        var endpoint = Endpoint(session, remote);
        new ClientBindings().Synchronize([endpoint], []);
        Assert.Equal("The bound client was removed or is unavailable.", endpoint.SourceError);
        Assert.True(endpoint.IsClientBound);
        Assert.False(endpoint.CanEditValue);
    }

    [Fact]
    public async Task SourceReferencesAndClientTables_RoundTripWithoutLivePermissionsChangingConfiguration()
    {
        await using var session = Session(new TestPlugin());
        var remote = session.AddTag(new ClientTagDocument { Address = "valid", DataType = TagDataType.Int32, Writable = false });
        var before = JsonSerializer.Serialize(session.ToDocument(), ProjectSerializer.Options);
        await session.ReadAsync(TestContext.Current.CancellationToken);
        Assert.True(remote.Writable);
        Assert.Equal(before, JsonSerializer.Serialize(session.ToDocument(), ProjectSerializer.Options));
        var doc = TagDocument.From(Endpoint(session, remote));
        var restored = JsonSerializer.Deserialize<TagDocument>(JsonSerializer.Serialize(doc, ProjectSerializer.Options), ProjectSerializer.Options)!.ToTag();
        Assert.Equal(session.Id, restored.ClientId);
        Assert.Equal(remote.Id, restored.ClientTagId);
    }

    [Fact]
    public async Task ConnectionReset_DropsPendingWritesAndInvalidatesCachedValues()
    {
        var plugin = new TestPlugin();
        await using var session = Session(plugin);
        var remote = session.AddTag(new ClientTagDocument { Address = "valid", DataType = TagDataType.Int32 });
        await session.ReadAsync(TestContext.Current.CancellationToken);
        remote.RequestWrite(99);
        await session.ResetConnectionAsync();
        Assert.Null(remote.Value);
        Assert.Equal("Not read yet", remote.Error);
        Assert.False(remote.CanWrite);
        Assert.False(remote.WritePending);
        await session.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Empty(plugin.Client.Writes);
        Assert.Equal(42, remote.Value);
    }

    [Fact]
    public void ManualWriteDeclaration_IsConservativeAndChangesImmediately()
    {
        var remote = new ClientTag(new ClientTagDocument { Address = "HR:0" });
        remote.SetState(12, null, true);
        Assert.False(remote.CanWrite);
        remote.DeclaredWritable = true;
        Assert.True(remote.CanWrite);
        remote.DeclaredWritable = false;
        Assert.False(remote.CanWrite);
    }

    [Fact]
    public void LegacyLinks_MigrateToClientsAndBindings_OnlyOnce()
    {
        var doc = new ProjectDocument
        {
            Devices = [new DeviceDocument { Name = "Endpoint", Tags = [new TagDocument { Name = "PV", Address = "local" }] }],
            Links = [new LinkDocument { PluginId = "test", Name = "Old", AutoStart = true, Points = [new LinkPointDocument { Source = "valid", Target = "Endpoint/PV", Direction = LinkDirection.ReadWrite }] }],
        };
        ClientMigration.Upgrade(doc);
        ClientMigration.Upgrade(doc);
        var client = Assert.Single(doc.Clients);
        var remote = Assert.Single(client.Tags);
        Assert.Empty(doc.Links);
        Assert.True(client.AutoPoll);
        Assert.True(remote.Writable);
        Assert.Equal(client.Id, doc.Devices[0].Tags[0].ClientId);
        Assert.Equal(remote.Id, doc.Devices[0].Tags[0].ClientTagId);
    }

    [Fact]
    public async Task LogicReadsAndWritesClientTagsAndReportsErrors()
    {
        var plugin = new TestPlugin();
        await using var session = Session(plugin);
        var remote = session.AddTag(new ClientTagDocument { Name = "Input", Address = "valid", DataType = TagDataType.Int32 });
        var tags = new ClientLogicTags();
        tags.Refresh([session]);
        string reference = Assert.Single(tags.References);
        var directory = new ClientDirectory(tags);
        var program = new LogicProgram
        {
            Blocks =
            [
                new LogicBlock { Id = "read", Type = "TAG_IN", Params = { ["Tag"] = reference } },
                new LogicBlock { Id = "write", Type = "TAG_OUT", Params = { ["Tag"] = reference } },
                new LogicBlock { Id = "value", Type = "CONST", Params = { ["Value"] = "73" } },
            ],
            Wires = [new LogicWire { FromBlock = "value", FromPort = "Out", ToBlock = "write", ToPort = "In" }],
        };
        using var compiled = CompiledProgram.Compile(program);
        compiled.Scan(directory);
        Assert.Equal("Not read yet", compiled.Snapshot.Blocks["read"].Error);
        Assert.Equal("Not read yet", compiled.Snapshot.Blocks["write"].Error);

        await session.ReadAsync(TestContext.Current.CancellationToken);
        compiled.Scan(directory);
        Assert.Equal(42, compiled.Snapshot.Blocks["read"].Outputs[0]);
        Assert.Null(compiled.Snapshot.Blocks["write"].Error);
        await session.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(73, remote.Value);
        Assert.Contains(73, plugin.Client.Writes);

        plugin.Client.Writable = false;
        program.Blocks.Single(b => b.Id == "value").Params["Value"] = "74";
        using (var failed = CompiledProgram.Compile(program))
        {
            failed.Scan(directory);
            failed.Scan(directory);
            Assert.Contains("read-only", failed.Snapshot.Blocks["write"].Error);
            Assert.DoesNotContain(74, plugin.Client.Writes);
        }
        plugin.Client.Writable = true;
        remote.SetState(73, null, false);
        compiled.Scan(directory);
        Assert.Contains("read-only", compiled.Snapshot.Blocks["write"].Error);
        remote.SetState(73, "Remote failure", true);
        compiled.Scan(directory);
        Assert.Equal("Remote failure", compiled.Snapshot.Blocks["read"].Error);
        Assert.Equal("Remote failure", compiled.Snapshot.Blocks["write"].Error);
        remote.SetState("not a number", null, true);
        compiled.Scan(directory);
        Assert.Contains("not numeric", compiled.Snapshot.Blocks["read"].Error);
    }

    [Fact]
    public async Task ClientReferencesSurviveRenamesAndGroupRoundTrips()
    {
        await using var session = Session(new TestPlugin());
        session.Group = "Plant A";
        var tag = session.AddTag(new ClientTagDocument { Id = "tag/1", Name = "PV", Address = "valid" });
        var tags = new ClientLogicTags();
        tags.Refresh([session]);
        var oldReference = Assert.Single(tags.References);
        var facade = tags.Find(oldReference);
        session.Name = "Renamed client";
        tag.Name = "Renamed {tag}";
        tags.Refresh([session]);
        Assert.Same(facade, tags.Find(oldReference));
        var renamed = Assert.Single(tags.References);
        Assert.Contains("Renamed client/Renamed %7Btag%7D", renamed);
        Assert.Equal(renamed, LogicBinding.Substitute(renamed, new Dictionary<string, string>()));
        var saved = JsonSerializer.Deserialize<ClientDocument>(JsonSerializer.Serialize(session.ToDocument(), ProjectSerializer.Options), ProjectSerializer.Options)!;
        Assert.Equal("Plant A", saved.Group);
        session.Tags.Remove(tag);
        tags.Refresh([session]);
        Assert.Null(tags.Find(oldReference));
    }

    private sealed class ClientDirectory(ClientLogicTags tags) : ITagDirectory
    {
        public SimTag? Find(string reference) => tags.Find(reference);
    }

    private static ClientSession Session(TestPlugin plugin) => new(plugin, "client", "Test client", new object());
    private static SimTag Endpoint(ClientSession client, ClientTag remote) => new()
    {
        Name = "Endpoint tag", Address = "local", DataType = TagDataType.Int32, Writable = true,
        ClientId = client.Id, ClientTagId = remote.Id, Binding = new NamedTagStore().Bind("local", TagDataType.Int32),
    };

    private sealed record WriteRequest(int Value);
    private sealed class TestClient : IProtocolClient, IProtocolTagAccess
    {
        public bool Writable { get; set; } = true;
        private int _value = 42;
        public List<int> Writes { get; } = [];
        public bool IsConnected => true;
        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task<bool> IsTagWritableAsync(LinkPoint point, CancellationToken cancellationToken = default) => Task.FromResult(Writable);
        public Task<ClientResult> ExecuteAsync(object request, CancellationToken cancellationToken = default)
        {
            if (request is WriteRequest write) { _value = write.Value; Writes.Add(write.Value); }
            return Task.FromResult(request is string address && address != "valid"
                ? ClientResult.Fail("Illegal data address", TimeSpan.Zero)
                : ClientResult.Ok("OK", [new ClientResultRow("valid", _value.ToString(), _value.ToString()) { Typed = _value }], TimeSpan.Zero));
        }
    }
    private sealed class TestPlugin : IProtocolPlugin
    {
        public TestClient Client { get; } = new();
        public string Id => "test";
        public string DisplayName => "Test";
        public string Description => "Test protocol";
        public string AddressHelp => "valid";
        public Type ServerSettingsType => typeof(object);
        public Type? ClientSettingsType => typeof(object);
        public bool SupportsLinks => true;
        public string DefaultTagAddress(int n) => "valid";
        public object CreateServerSettings(IEnumerable<object> existing) => new();
        public IDeviceDataModel CreateDataModel(object settings) => throw new NotSupportedException();
        public IProtocolServer CreateServer(object settings, IDeviceDataModel model, ServerContext context) => throw new NotSupportedException();
        public IEnumerable<SimTag> CreateSampleTags() => [];
        public string DescribeServer(object settings) => "test";
        public object CreateClientSettings() => new();
        public IProtocolClient CreateClient(object settings, ClientContext context) => Client;
        public IReadOnlyList<LinkRead> CreateLinkReads(IReadOnlyList<LinkPoint> points) => [new LinkRead(points[0].Address, [0])];
        public object CreateLinkWrite(LinkPoint point, object value) => new WriteRequest(Convert.ToInt32(value));
    }
}
