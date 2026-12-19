using System.Net;
using System.Net.Sockets;
using Opc.Ua;
using ProtoSim.Core.Data;
using ProtoSim.Core.Diagnostics;
using ProtoSim.Core.Protocols;
using ProtoSim.Protocols.OpcUa;
using ServerState = ProtoSim.Core.Protocols.ServerState;

namespace ProtoSim.OpcUa.Tests;

public class DataModelTests
{
    [Theory]
    [InlineData("Plant/Tank1/Level", "Plant/Tank1/Level")]
    [InlineData(" Plant / Tank1 /Level ", "Plant/Tank1/Level")]
    [InlineData("Plant\\Tank1", "Plant/Tank1")]
    [InlineData("ns=2;s=A/B", "A/B")]
    [InlineData("Motor.Speed", "Motor.Speed")]
    [InlineData(" BOB . MARY.SUE.PV ", "BOB.MARY.SUE.PV")]
    [InlineData("Plant.Tank1/ Level", "Plant.Tank1/Level")]
    [InlineData("/DA/s=0:RPL10_FWM!MCUP01_HX_FWSL_BPVLV_ACT.PosFbAi", "DA/RPL10_FWM/MCUP01_HX_FWSL_BPVLV_ACT/PosFbAi")]
    public void NormalizesPaths(string input, string expected) => Assert.Equal(expected, OpcUaDataModel.NormalizePath(input));

    [Theory]
    [InlineData("")]
    [InlineData("A//B")]
    [InlineData("A..B")]
    [InlineData("A.")]
    [InlineData("ns=2;i=5")]
    [InlineData("A/B;C")]
    public void RejectsBadPaths(string input) => Assert.Throws<FormatException>(() => OpcUaDataModel.NormalizePath(input));

    [Fact]
    public void SharedPath_IsRefCounted()
    {
        var model = new OpcUaDataModel();
        int added = 0, removed = 0;
        model.VariableAdded += _ => added++;
        model.VariableRemoved += _ => removed++;

        var a = model.Bind("X/Y", TagDataType.Int32, WordOrder.ABCD);
        var b = model.Bind("X/Y", TagDataType.Int32, WordOrder.ABCD);
        Assert.Equal(1, added);
        a.Write(42);
        Assert.Equal(42, b.Read());

        a.Dispose();
        a.Dispose(); // idempotent
        Assert.Equal(0, removed);
        b.Dispose();
        Assert.Equal(1, removed);
        Assert.Empty(model.Variables);
    }

    [Fact]
    public void RejectsTypeAndFolderConflicts()
    {
        var model = new OpcUaDataModel();
        model.Bind("A/B", TagDataType.Float64, WordOrder.ABCD);
        Assert.Throws<FormatException>(() => model.Bind("A/B", TagDataType.Int16, WordOrder.ABCD));
        Assert.Throws<FormatException>(() => model.Bind("A", TagDataType.Int16, WordOrder.ABCD));     // A is a folder
        Assert.Throws<FormatException>(() => model.Bind("A/B/C", TagDataType.Int16, WordOrder.ABCD)); // A/B is a variable
    }

    [Fact]
    public void Strings_AreSupported()
    {
        var model = new OpcUaDataModel();
        var b = model.Bind("Msg", TagDataType.String, WordOrder.ABCD);
        Assert.Equal("", b.Read());
        b.Write("hello, world");
        Assert.Equal("hello, world", b.Read());
    }

    [Theory]
    [InlineData("RPL10_FWM!", "MCUP01.PosFbAi", "ns=2;s=RPL10_FWM!MCUP01.PosFbAi")]
    [InlineData(" RPL10_FWM! ", " MCUP01 . PosFbAi ", "ns=2;s=RPL10_FWM!MCUP01.PosFbAi")]
    [InlineData("", "MCUP01.PosFbAi", "ns=2;s=MCUP01.PosFbAi")]
    [InlineData("RPL10_FWM!", "ns=2;s=Exact.Id", "ns=2;s=Exact.Id")]
    [InlineData("RPL10_FWM!", "/DA/s=0:Dev!Obj.Prop", "ns=2;s=/DA/s=0:Dev!Obj.Prop")]
    public void TagPrefix_AppliesOnlyToPlainPaths(string prefix, string address, string expected) =>
        Assert.Equal(expected, new OpcUaPlugin().LinkSourceAddress(new OpcUaServerSettings { TagPrefix = prefix }, address));

    [Theory]
    [InlineData("A;B")]
    [InlineData("A<B")]
    [InlineData("A\tB")]
    public void TagPrefix_RejectsInvalidCharacters(string prefix) =>
        Assert.Throws<FormatException>(() => new OpcUaPlugin().LinkSourceAddress(new OpcUaServerSettings { TagPrefix = prefix }, "A.B"));
}

/// <summary>Starts a real OPC UA server once and talks to it with the ProtoSim client over loopback.</summary>
public sealed class ServerFixture : IAsyncLifetime
{
    public OpcUaDataModel Model { get; } = new();
    public OpcUaServerSettings Settings { get; } = new() { Port = FreePort(), UserName = "operator", Password = "secret" };
    public ServerStatistics Stats { get; } = new();
    public FaultSettings Faults { get; } = new();
    public OpcUaServer Server { get; private set; } = null!;
    public ITagBinding Level { get; private set; } = null!;
    public ITagBinding Setpoint { get; private set; } = null!;

    public static string PkiRoot { get; } = Path.Combine(Path.GetTempPath(), "ProtoSimTests", "pki");

    public async Task InitializeAsync()
    {
        OpcUaConfiguration.PkiRoot = PkiRoot;
        Level = Model.Bind("Plant/Tank1/Level", TagDataType.Float64, WordOrder.ABCD);
        Setpoint = Model.Bind("Plant/Setpoints/Level", TagDataType.Float64, WordOrder.ABCD);
        Level.Write(12.5);
        Server = new OpcUaServer(Settings, Model, new ServerContext(new TrafficLog(), Faults, Stats));
        await Server.StartAsync();
    }

    public async Task DisposeAsync() => await Server.DisposeAsync();

    public string Url => $"opc.tcp://localhost:{Settings.Port}";

    public OpcUaClient NewClient(Action<OpcUaClientSettings>? configure = null)
    {
        var s = new OpcUaClientSettings { EndpointUrl = Url, OperationTimeoutMs = 10_000 };
        configure?.Invoke(s);
        return new OpcUaClient(s, new ClientContext(new TrafficLog()));
    }

    internal static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    ValueTask IAsyncLifetime.InitializeAsync()
    {
        return new ValueTask(InitializeAsync());
    }

    ValueTask IAsyncDisposable.DisposeAsync()
    {
        return new ValueTask(DisposeAsync());
    }
}

public sealed class LoopbackTests(ServerFixture fx) : IClassFixture<ServerFixture>
{
    private static OpcUaClientRequest Req(OpcUaOperation op, string nodes = "", string values = "") =>
        new() { Operation = op, NodeIds = nodes, Values = values, SamplingIntervalMs = 100 };

    [Fact]
    public async Task NativeBrowseAndAccess_UseRemoteMetadata()
    {
        using var locked = fx.Model.Bind("Browser/Locked", TagDataType.Int32, WordOrder.ABCD);
        locked.RemoteWritable = false;
        using var writable = fx.Model.Bind("Browser/Writable", TagDataType.Float32, WordOrder.ABCD);
        writable.RemoteWritable = true;
        await using var client = fx.NewClient();
        var ct = TestContext.Current.CancellationToken;
        var tags = await client.BrowseTagsAsync(ct);
        var a = Assert.Single(tags, t => t.Address == "ns=2;s=Browser/Locked");
        var b = Assert.Single(tags, t => t.Address == "ns=2;s=Browser/Writable");
        Assert.Equal(TagDataType.Int32, a.DataType);
        Assert.False(a.Writable);
        Assert.Equal(TagDataType.Float32, b.DataType);
        Assert.True(b.Writable);
        Assert.False(await client.IsTagWritableAsync(new LinkPoint(a.Address, a.DataType), ct));
        Assert.True(await client.IsTagWritableAsync(new LinkPoint(b.Address, b.DataType), ct));
        var error = await Assert.ThrowsAsync<ServiceResultException>(() => client.IsTagWritableAsync(new LinkPoint("ns=2;s=missing", TagDataType.Int32), ct));
        Assert.Equal(StatusCodes.BadNodeIdUnknown, error.StatusCode.Code);
    }

    [Fact]
    public async Task RemoteAccess_ServiceFailureThrows()
    {
        await using var client = fx.NewClient();
        var ct = TestContext.Current.CancellationToken;
        await client.ConnectAsync(ct);
        fx.Faults.ErrorResponsePercent = 100;
        try
        {
            var error = await Assert.ThrowsAsync<ServiceResultException>(() => client.IsTagWritableAsync(new LinkPoint("Plant/Tank1/Level", TagDataType.Float64), ct));
            Assert.Equal(StatusCodes.BadInternalError, error.StatusCode.Code);
        }
        finally { fx.Faults.ErrorResponsePercent = 0; }
    }

    [Fact]
    public async Task LinkRead_DoesNotConvertBadRowsToValues()
    {
        await using var client = fx.NewClient();
        var plan = Assert.Single(new OpcUaPlugin().CreateLinkReads([new("ns=2;s=Plant/Tank1/Level", TagDataType.Float64), new("ns=2;s=missing", TagDataType.String)]));
        var result = await client.ExecuteAsync(plan.Request, TestContext.Current.CancellationToken);
        Assert.True(result.Success, result.Message);
        Assert.NotNull(plan.Value!(0, result.Rows[0]));
        Assert.StartsWith("Bad", result.Rows[1].Raw);
        Assert.Null(plan.Value!(1, result.Rows[1]));
        Assert.Null(plan.Value!(1, new ClientResultRow("missing", "Uncertain · Int32", "42") { Typed = 42 }));
        Assert.Null(plan.Value!(1, new ClientResultRow("array", "Good · Int32", "[1, 2]")));
    }

    [Fact]
    public async Task Browse_ShowsTagHierarchy()
    {
        await using var client = fx.NewClient();
        var r = await client.ExecuteAsync(Req(OpcUaOperation.Browse), TestContext.Current.CancellationToken);
        Assert.True(r.Success, r.Message);
        var level = Assert.Single(r.Rows, row => row.Raw == "ns=2;s=Plant/Tank1/Level");
        Assert.Equal(ValueConverter.Format(fx.Level.Read()), level.Value); // other tests change the value
        Assert.Equal("Level", level.Address.Trim());
        Assert.DoesNotContain(r.Rows, row => row.Address.Trim() == "Aliases/"); // standard folders hidden
        Assert.Contains(r.Rows, row => row.Raw == "ns=2;s=Plant/Tank1"); // folder
        Assert.Equal(ServerState.Running, fx.Server.State);
    }

    [Fact]
    public async Task Read_AddressWithLeadingSlashAndStringIdentifierPrefix()
    {
        const string address = "/DA/s=0:RPL10_FWM!MCUP01_HX_FWSL_BPVLV_ACT.PosFbAi";
        using var tag = fx.Model.Bind(address, TagDataType.Float64, WordOrder.ABCD);
        tag.Write(12.75);
        await using var client = fx.NewClient();
        var browse = await client.ExecuteAsync(Req(OpcUaOperation.Browse), TestContext.Current.CancellationToken);
        Assert.True(browse.Success, browse.Message);
        Assert.Contains(browse.Rows, row => row.Raw == "ns=2;s=DA");
        Assert.Contains(browse.Rows, row => row.Raw == "ns=2;s=DA/RPL10_FWM");
        Assert.Contains(browse.Rows, row => row.Raw == "ns=2;s=DA/RPL10_FWM/MCUP01_HX_FWSL_BPVLV_ACT");
        var property = Assert.Single(browse.Rows, row => row.Address.Trim() == "PosFbAi");
        Assert.Equal("ns=2;s=/DA/s=0:RPL10_FWM!MCUP01_HX_FWSL_BPVLV_ACT.PosFbAi", property.Raw);

        var r = await client.ExecuteAsync(Req(OpcUaOperation.Read, property.Raw), TestContext.Current.CancellationToken);
        Assert.True(r.Success, r.Message);
        Assert.Equal(12.75, Assert.Single(r.Rows).Typed);
    }

    [Fact]
    public async Task Read_ReflectsLocalChanges()
    {
        await using var client = fx.NewClient();
        fx.Level.Write(77.25);
        var r = await client.ExecuteAsync(Req(OpcUaOperation.Read, "ns=2;s=Plant/Tank1/Level"), TestContext.Current.CancellationToken);
        Assert.True(r.Success, r.Message);
        Assert.Equal("77.25", Assert.Single(r.Rows).Value);
        Assert.StartsWith("Good · Double", r.Rows[0].Raw);
    }

    [Fact]
    public async Task Write_UpdatesModel()
    {
        await using var client = fx.NewClient();
        var r = await client.ExecuteAsync(Req(OpcUaOperation.Write, "ns=2;s=Plant/Setpoints/Level", "55.5"), TestContext.Current.CancellationToken);
        Assert.True(r.Success, r.Message);
        Assert.Equal(55.5, fx.Setpoint.Read());
    }

    [Theory]
    [InlineData("55.5", 55.5f)]
    [InlineData("110.96160125732422", 110.96160125732422f)]
    public async Task Write_Float32_UpdatesModel(string input, float expected)
    {
        using var tag = fx.Model.Bind("Plant/Setpoints/Float32", TagDataType.Float32, WordOrder.ABCD);
        await using var client = fx.NewClient();
        var r = await client.ExecuteAsync(Req(OpcUaOperation.Write, "ns=2;s=Plant/Setpoints/Float32", input), TestContext.Current.CancellationToken);
        Assert.True(r.Success, r.Message);
        Assert.Equal(expected, Assert.IsType<float>(tag.Read()));

        var read = await client.ExecuteAsync(Req(OpcUaOperation.Read, "ns=2;s=Plant/Setpoints/Float32"), TestContext.Current.CancellationToken);
        Assert.True(read.Success, read.Message);
        var row = Assert.Single(read.Rows);
        Assert.StartsWith("Good · Float", row.Raw);
        Assert.Equal(expected, Assert.IsType<float>(row.Typed));
    }

    [Fact]
    public async Task DottedAddress_BrowsesAsTreeUnderObjects()
    {
        var pv = fx.Model.Bind("BOB.MARY.SUE.PV", TagDataType.Float64, WordOrder.ABCD); // added while running
        pv.Write(4.5);
        try
        {
            await using var client = fx.NewClient();
            var r = await client.ExecuteAsync(Req(OpcUaOperation.Browse), TestContext.Current.CancellationToken);
            Assert.True(r.Success, r.Message);
            // Indentation is two spaces per level below Objects.
            Assert.Contains(r.Rows, row => row.Address == "BOB/" && row.Raw == "ns=2;s=BOB");
            Assert.Contains(r.Rows, row => row.Address == "  MARY/" && row.Raw == "ns=2;s=BOB/MARY");
            Assert.Contains(r.Rows, row => row.Address == "    SUE/" && row.Raw == "ns=2;s=BOB/MARY/SUE");
            var leaf = Assert.Single(r.Rows, row => row.Raw == "ns=2;s=BOB.MARY.SUE.PV");
            Assert.Equal("      PV", leaf.Address);
            Assert.Equal("4.5", leaf.Value);

            var read = await client.ExecuteAsync(Req(OpcUaOperation.Read, "ns=2;s=BOB.MARY.SUE.PV"), TestContext.Current.CancellationToken);
            Assert.Equal(4.5, Assert.Single(read.Rows).Typed);
        }
        finally
        {
            pv.Dispose();
        }
    }

    [Fact]
    public async Task Write_NotWriteableTag_IsRejected()
    {
        var locked = fx.Model.Bind("Plant/Setpoints/Locked", TagDataType.Float64, WordOrder.ABCD);
        locked.Write(1.5);
        locked.RemoteWritable = false;
        try
        {
            await using var client = fx.NewClient();
            var r = await client.ExecuteAsync(Req(OpcUaOperation.Write, "ns=2;s=Plant/Setpoints/Locked", "9"), TestContext.Current.CancellationToken);
            Assert.False(r.Success);
            Assert.Contains("BadNotWritable", r.Message);
            Assert.Equal(1.5, locked.Read());

            locked.RemoteWritable = true;
            r = await client.ExecuteAsync(Req(OpcUaOperation.Write, "ns=2;s=Plant/Setpoints/Locked", "9"), TestContext.Current.CancellationToken);
            Assert.True(r.Success, r.Message);
            Assert.Equal(9.0, locked.Read());
        }
        finally
        {
            locked.Dispose();
        }
    }

    [Fact]
    public async Task Read_RowsCarryTypedValues()
    {
        await using var client = fx.NewClient();
        fx.Level.Write(3.25);
        var r = await client.ExecuteAsync(Req(OpcUaOperation.Read, "ns=2;s=Plant/Tank1/Level"), TestContext.Current.CancellationToken);
        Assert.True(r.Success, r.Message);
        Assert.Equal(3.25, Assert.Single(r.Rows).Typed);
    }

    [Fact]
    public async Task Write_WrongType_Fails()
    {
        await using var client = fx.NewClient();
        var r = await client.ExecuteAsync(Req(OpcUaOperation.Write, "ns=2;s=Plant/Setpoints/Level", "not a number"), TestContext.Current.CancellationToken);
        Assert.False(r.Success);
    }

    [Fact]
    public async Task Subscribe_ReceivesChanges()
    {
        await using var client = fx.NewClient();
        var req = Req(OpcUaOperation.Subscribe, "ns=2;s=Plant/Tank1/Level");
        await client.ExecuteAsync(req, TestContext.Current.CancellationToken);

        fx.Level.Write(1.0);
        await Task.Delay(400, TestContext.Current.CancellationToken);
        fx.Level.Write(2.0);

        string? last = null;
        for (int i = 0; i < 30 && last != "2"; i++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            var r = await client.ExecuteAsync(req, TestContext.Current.CancellationToken);
            Assert.True(r.Success, r.Message);
            last = r.Rows[0].Value;
        }
        Assert.Equal("2", last);
    }

    [Fact]
    public async Task NodesAppearAndDisappearWhileRunning()
    {
        await using var client = fx.NewClient();
        var temp = fx.Model.Bind("Dynamic/Temp", TagDataType.Int32, WordOrder.ABCD);
        temp.Write(7);
        var r = await client.ExecuteAsync(Req(OpcUaOperation.Read, "ns=2;s=Dynamic/Temp"), TestContext.Current.CancellationToken);
        Assert.Equal("7", Assert.Single(r.Rows).Value);

        temp.Dispose();
        r = await client.ExecuteAsync(Req(OpcUaOperation.Read, "ns=2;s=Dynamic/Temp"), TestContext.Current.CancellationToken);
        Assert.StartsWith("BadNodeIdUnknown", Assert.Single(r.Rows).Raw);
    }

    [Fact]
    public async Task UserLogin_AcceptsCorrectPassword_RejectsWrong()
    {
        await using (var good = fx.NewClient(s => { s.UserName = "operator"; s.Password = "secret"; }))
        {
            var r = await good.ExecuteAsync(Req(OpcUaOperation.Read, "ns=2;s=Plant/Tank1/Level"), TestContext.Current.CancellationToken);
            Assert.True(r.Success, r.Message);
        }
        await using var bad = fx.NewClient(s => { s.UserName = "operator"; s.Password = "nope"; });
        var fail = await bad.ExecuteAsync(Req(OpcUaOperation.Read, "ns=2;s=Plant/Tank1/Level"), TestContext.Current.CancellationToken);
        Assert.False(fail.Success);
    }

    [Fact]
    public async Task SecureConnection_Works()
    {
        await using var client = fx.NewClient(s => s.UseSecurity = true);
        var r = await client.ExecuteAsync(Req(OpcUaOperation.Read, "ns=2;s=Plant/Tank1/Level"), TestContext.Current.CancellationToken);
        Assert.True(r.Success, r.Message);
    }

    [Fact]
    public async Task FaultInjection_ErrorResponse()
    {
        await using var client = fx.NewClient();
        await client.ConnectAsync(TestContext.Current.CancellationToken);
        fx.Faults.ErrorResponsePercent = 100;
        try
        {
            var r = await client.ExecuteAsync(Req(OpcUaOperation.Read, "ns=2;s=Plant/Tank1/Level"), TestContext.Current.CancellationToken);
            Assert.False(r.Success);
            Assert.Contains("BadInternalError", r.Message);
        }
        finally
        {
            fx.Faults.ErrorResponsePercent = 0;
        }
    }

    [Fact]
    public async Task ConnectionsAndStatistics_AreTracked()
    {
        await using var client = fx.NewClient();
        await client.ConnectAsync(TestContext.Current.CancellationToken);
        Assert.Contains(fx.Server.GetConnections(), c => c.RemoteEndPoint.Contains("ProtoSim client"));
        Assert.True(fx.Stats.ActiveConnections >= 1);
        Assert.True(fx.Stats.Requests > 0);
    }

    [Fact]
    public async Task TagPrefix_IsAddedToVariableNodeIds()
    {
        var ct = TestContext.Current.CancellationToken;
        var model = new OpcUaDataModel();
        using var tag = model.Bind("MCUP01.PosFbAi", TagDataType.Float64, WordOrder.ABCD);
        using var exact = model.Bind("/DA/s=0:Dev!Obj.Prop", TagDataType.Int32, WordOrder.ABCD);
        tag.Write(3.5);
        var settings = new OpcUaServerSettings { Port = ServerFixture.FreePort(), TagPrefix = "RPL10_FWM!" };
        await using var server = new OpcUaServer(settings, model, new ServerContext(new TrafficLog(), new FaultSettings(), new ServerStatistics()));
        await server.StartAsync(ct);

        await using var client = new OpcUaClient(
            new OpcUaClientSettings { EndpointUrl = $"opc.tcp://localhost:{settings.Port}", OperationTimeoutMs = 10_000 },
            new ClientContext(new TrafficLog()));
        var browse = await client.ExecuteAsync(Req(OpcUaOperation.Browse), ct);
        Assert.True(browse.Success, browse.Message);
        Assert.Equal("ns=2;s=RPL10_FWM!MCUP01.PosFbAi", Assert.Single(browse.Rows, row => row.Address.Trim() == "PosFbAi").Raw);
        Assert.Equal("ns=2;s=/DA/s=0:Dev!Obj.Prop", Assert.Single(browse.Rows, row => row.Address.Trim() == "Prop").Raw);
        Assert.Contains(browse.Rows, row => row.Raw == "ns=2;s=MCUP01"); // folders keep the plain path

        var r = await client.ExecuteAsync(Req(OpcUaOperation.Read, "ns=2;s=RPL10_FWM!MCUP01.PosFbAi"), ct);
        Assert.True(r.Success, r.Message);
        Assert.Equal(3.5, Assert.Single(r.Rows).Typed);
    }

    [Fact]
    public async Task TagPrefix_InvalidPrefixFailsStart()
    {
        var settings = new OpcUaServerSettings { Port = ServerFixture.FreePort(), TagPrefix = "A;B" };
        await using var server = new OpcUaServer(settings, new OpcUaDataModel(), new ServerContext(new TrafficLog(), new FaultSettings(), new ServerStatistics()));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => server.StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains("tag name prefix", ex.Message);
    }
}
