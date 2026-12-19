using System.Net;
using System.Net.Sockets;
using System.Text;
using ProtoSim.Core.Data;
using ProtoSim.Core.Diagnostics;
using ProtoSim.Core.Logic;
using ProtoSim.Core.Network;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;
using ProtoSim.Protocols.Iec61499;

namespace ProtoSim.Iec61499.Tests;

public sealed class AddressAndLiteralTests
{
    [Theory]
    [InlineData("RES0.PumpCtl.START", "RES0", "PumpCtl", "START")]
    [InlineData(" RES0.Line1.Pump.SPEED_SP ", "RES0", "Line1.Pump", "SPEED_SP")]
    public void ParsesPins(string text, string resource, string fb, string pin)
    {
        var a = Iec61499Address.Parse(text);
        Assert.Equal((resource, fb, pin), (a.Resource, a.Fb, a.Pin));
        Assert.Equal($"{fb}.{pin}", a.FbPin);
    }

    [Theory]
    [InlineData("PumpCtl.START")]
    [InlineData("RES0..START")]
    [InlineData("RES0.Pump Ctl.START")]
    [InlineData("")]
    public void RejectsBadPins(string text) => Assert.Throws<FormatException>(() => Iec61499Address.Parse(text));

    [Theory]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    [InlineData("42", 42L)]
    [InlineData("-1_000", -1000L)]
    [InlineData("3.5", 3.5)]
    [InlineData("REAL#2.5", 2.5)]
    [InlineData("DINT#-7", -7L)]
    [InlineData("BOOL#1", true)]
    [InlineData("16#FF", 255L)]
    [InlineData("INT#2#1010", 10L)]
    [InlineData("T#1s500ms", 1500L)]
    [InlineData("TIME#1m", 60_000L)]
    [InlineData("T#0.5s", 500L)]
    [InlineData("'it$'s $$5$N'", "it's $5\n")]
    [InlineData("STRING#'abc'", "abc")]
    [InlineData("\"wide\"", "wide")]
    [InlineData("DT#2024-01-01-12:00:00", "DT#2024-01-01-12:00:00")]
    public void ParsesLiterals(string text, object expected) => Assert.Equal(expected, Iec61499Literal.Parse(text));

    [Theory]
    [InlineData(true, TagDataType.Bool, "TRUE")]
    [InlineData(5, TagDataType.Int16, "5")]
    [InlineData(2f, TagDataType.Float32, "2.0")]
    [InlineData(2.25, TagDataType.Float64, "2.25")]
    [InlineData("it's", TagDataType.String, "'it$'s'")]
    public void FormatsLiterals(object value, TagDataType type, string expected) => Assert.Equal(expected, Iec61499Literal.Format(value, type));

    [Fact]
    public void FramesStringsLikeTheComplianceProfile()
    {
        // 4diac FORTE: 0x50, 2-byte length, bytes; a request is destination then command.
        var frame = Iec61499Wire.EncodeRequest("", "<Request ID=\"1\" Action=\"READ\"><Watches/></Request>");
        Assert.Equal([0x50, 0x00, 0x00, 0x50, 0x00, 0x32], frame[..6]);
        Assert.Equal(["", "<Request ID=\"1\" Action=\"READ\"><Watches/></Request>"], Iec61499Wire.DecodeStrings(frame));
        Assert.Throws<FormatException>(() => Iec61499Wire.DecodeStrings([0x51, 0, 0]));
    }
}

/// <summary>The client against the simulated device over loopback TCP.</summary>
public sealed class DeviceAndClientTests : IAsyncLifetime
{
    private readonly Iec61499Settings _settings = new() { BindAddress = "127.0.0.1", Port = 0 };
    private readonly Iec61499DataModel _model = new();
    private readonly ServerStatistics _stats = new();
    private readonly List<ITagBinding> _bindings = [];
    private Iec61499Device _device = null!;
    private Iec61499Client _client = null!;
    private ITagBinding _start = null!, _speed = null!, _level = null!, _count = null!, _reset = null!, _recipe = null!;

    private ITagBinding Bind(string address, TagDataType type, bool writable = true)
    {
        var b = _model.Bind(address, type, WordOrder.ABCD);
        b.RemoteWritable = writable;
        _bindings.Add(b);
        return b;
    }

    public async ValueTask InitializeAsync()
    {
        _start = Bind("RES0.PumpCtl.START", TagDataType.Bool);
        _speed = Bind("RES0.PumpCtl.SPEED_SP", TagDataType.Float32);
        _level = Bind("RES0.TankLevel.PV", TagDataType.Float32, writable: false);
        _count = Bind("RES1.Line1.Counter.CV", TagDataType.Int32);
        _reset = Bind("RES1.Line1.Counter.R", TagDataType.Int32);
        _recipe = Bind("RES0.Recipe.NAME", TagDataType.String);
        _level.Write(42.5f);
        _count.Write(7);
        _device = new Iec61499Device(_settings, _model, new ServerContext(new TrafficLog(), new FaultSettings(), _stats));
        await _device.StartAsync(TestContext.Current.CancellationToken);
        _client = new Iec61499Client(new Iec61499ClientSettings { Port = _device.LocalEndPoint!.Port, TimeoutMs = 2000 }, new ClientContext(new TrafficLog()));
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _device.DisposeAsync();
        foreach (var b in _bindings) b.Dispose();
    }

    private Task<ClientResult> Run(Iec61499Request r) => _client.ExecuteAsync(r, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Write_SetsPins()
    {
        var r = await Run(new Iec61499Request { Operation = Iec61499Operation.Write, Pins = "RES0.PumpCtl.SPEED_SP", Value = "REAL#55.5" });
        Assert.True(r.Success, r.Message);
        Assert.Equal(55.5f, _speed.Read());

        Assert.True((await Run(new Iec61499Request { Operation = Iec61499Operation.Write, Pins = "RES0.PumpCtl.START", Value = "TRUE" })).Success);
        Assert.Equal(true, _start.Read());

        Assert.True((await Run(new Iec61499Request { Operation = Iec61499Operation.Write, Pins = "res0.recipe.name", Value = "'Batch $'A$''" })).Success);
        Assert.Equal("Batch 'A'", _recipe.Read());
    }

    [Fact]
    public async Task Write_IsRefusedForReadOnlyAndUnknownPins()
    {
        var r = await Run(new Iec61499Request { Operation = Iec61499Operation.Write, Pins = "RES0.TankLevel.PV", Value = "1" });
        Assert.False(r.Success);
        Assert.Contains("INVALID_OPERATION", r.Message);
        Assert.Equal(42.5f, _level.Read());

        r = await Run(new Iec61499Request { Operation = Iec61499Operation.Write, Pins = "RES0.Nope.IN", Value = "1" });
        Assert.Contains("NO_SUCH_OBJECT", r.Message);

        r = await Run(new Iec61499Request { Operation = Iec61499Operation.Write, Pins = "RES9.PumpCtl.START", Value = "1" });
        Assert.Contains("INVALID_DST", r.Message);

        r = await Run(new Iec61499Request { Operation = Iec61499Operation.Write, Pins = "RES0.PumpCtl.SPEED_SP", Value = "'abc'" });
        Assert.Contains("UNSUPPORTED_TYPE", r.Message);
    }

    [Fact]
    public async Task Read_UsesWatchesAcrossResources()
    {
        var r = await Run(new Iec61499Request { Pins = "RES0.TankLevel.PV, RES1.Line1.Counter.CV" });
        Assert.True(r.Success, r.Message);
        Assert.Equal(2, r.Rows.Count);
        Assert.Equal("RES0.TankLevel.PV", r.Rows[0].Address);
        Assert.Equal(42.5, r.Rows[0].Typed);
        Assert.Equal(7L, r.Rows[1].Typed);
        Assert.Equal(2, _model.Watches.Count);

        _count.Write(8);
        r = await Run(new Iec61499Request { Pins = "RES1.Line1.Counter.CV" });
        Assert.Equal(8L, r.Rows.Single().Typed);
    }

    [Fact]
    public async Task Read_RecreatesLostWatches_AndReportsMissingPins()
    {
        Assert.True((await Run(new Iec61499Request { Pins = "RES0.TankLevel.PV" })).Success);
        _model.Watches.Clear(); // runtime restarted
        var r = await Run(new Iec61499Request { Pins = "RES0.TankLevel.PV" });
        Assert.False(r.Success);
        r = await Run(new Iec61499Request { Pins = "RES0.TankLevel.PV, RES0.Missing.OUT" });
        Assert.True(r.Success, r.Message);
        Assert.Single(r.Rows);
        Assert.Contains("RES0.Missing.OUT: NO_SUCH_OBJECT", r.Message);
    }

    [Fact]
    public async Task Force_IsReportedByWatches_AndCanBeReleased()
    {
        Assert.True((await Run(new Iec61499Request { Operation = Iec61499Operation.Write, Pins = "RES0.PumpCtl.SPEED_SP", Value = "12", Force = true })).Success);
        var r = await Run(new Iec61499Request { Pins = "RES0.PumpCtl.SPEED_SP" });
        Assert.EndsWith("(forced)", r.Rows.Single().Value);
        Assert.Equal(12f, _speed.Read());

        Assert.True((await Run(new Iec61499Request { Operation = Iec61499Operation.Write, Pins = "RES0.PumpCtl.SPEED_SP", Value = "", Unforce = true })).Success);
        r = await Run(new Iec61499Request { Pins = "RES0.PumpCtl.SPEED_SP" });
        Assert.DoesNotContain("forced", r.Rows.Single().Value);
        Assert.Equal(12f, _speed.Read());
    }

    [Fact]
    public async Task TriggerEvent_CountsOnTheEventPin()
    {
        var r = await Run(new Iec61499Request { Operation = Iec61499Operation.TriggerEvent, Pins = "RES1.Line1.Counter.R" });
        Assert.True(r.Success, r.Message);
        await Run(new Iec61499Request { Operation = Iec61499Operation.TriggerEvent, Pins = "RES1.Line1.Counter.R" });
        Assert.Equal(2, _reset.Read());
    }

    [Fact]
    public async Task Query_ListsResourcesAndFbs()
    {
        var r = await Run(new Iec61499Request { Operation = Iec61499Operation.QueryFbs, Resource = "" });
        Assert.Equal(["RES0", "RES1"], r.Rows.Select(x => x.Address).Order());

        r = await Run(new Iec61499Request { Operation = Iec61499Operation.QueryFbs, Resource = "RES0" });
        Assert.Equal(["RES0.PumpCtl", "RES0.Recipe", "RES0.TankLevel"], r.Rows.Select(x => x.Address).Order());
        Assert.All(r.Rows, x => Assert.Equal("SIM_FB", x.Raw));
    }

    [Fact]
    public async Task Raw_SendsAnyCommand()
    {
        var r = await Run(new Iec61499Request { Operation = Iec61499Operation.Raw, Resource = "RES0", Xml = "<Request ID=\"99\" Action=\"START\"/>" });
        Assert.True(r.Success, r.Message);
        r = await Run(new Iec61499Request { Operation = Iec61499Operation.Raw, Resource = "RES0", Xml = "<Request ID=\"1\" Action=\"CREATE\"><FB Name=\"X\" Type=\"E_CYCLE\"/></Request>" });
        Assert.False(r.Success);
        Assert.Contains("UNSUPPORTED_CMD", r.Message);
    }

    [Fact]
    public async Task RawSocket_GetsTheWireResponse()
    {
        // What a 4diac-style tool sends: destination string, then the XML command, each as 0x50 + length + bytes.
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, _device.LocalEndPoint!.Port, TestContext.Current.CancellationToken);
        var stream = tcp.GetStream();
        var xml = "<Request ID=\"7\" Action=\"WRITE\"><Connection Source=\"TRUE\" Destination=\"PumpCtl.START\" /></Request>";
        var bytes = Encoding.ASCII.GetBytes(xml);
        byte[] frame = [0x50, 0x00, 0x04, .. "RES0"u8, 0x50, (byte)(bytes.Length >> 8), (byte)bytes.Length, .. bytes];
        await stream.WriteAsync(frame, TestContext.Current.CancellationToken);
        var header = new byte[3];
        await stream.ReadExactlyAsync(header, TestContext.Current.CancellationToken);
        Assert.Equal(0x50, header[0]);
        var body = new byte[(header[1] << 8) | header[2]];
        await stream.ReadExactlyAsync(body, TestContext.Current.CancellationToken);
        Assert.Equal("<Response ID=\"7\" />", Encoding.UTF8.GetString(body));
        Assert.Equal(true, _start.Read());
    }

    [Fact]
    public async Task Client_ReconnectsWhenTheRuntimeClosesAfterEachReply()
    {
        // A runtime that answers one command per connection.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var ct = TestContext.Current.CancellationToken;
        var serverTask = Task.Run(async () =>
        {
            for (int i = 0; i < 2; i++)
            {
                using var c = await listener.AcceptTcpClientAsync(ct);
                var s = c.GetStream();
                var dst = await ReadString(s, ct);
                var cmd = await ReadString(s, ct);
                var id = System.Xml.Linq.XElement.Parse(cmd).Attribute("ID")!.Value;
                var reply = Encoding.UTF8.GetBytes($"<Response ID=\"{id}\"/>");
                await s.WriteAsync((byte[])[0x50, (byte)(reply.Length >> 8), (byte)reply.Length, .. reply], ct);
            }
        }, ct);
        await using var client = new Iec61499Client(new Iec61499ClientSettings { Port = ((IPEndPoint)listener.LocalEndpoint).Port }, new ClientContext(new TrafficLog()));
        var w = new Iec61499Request { Operation = Iec61499Operation.Write, Pins = "RES0.A.B", Value = "1" };
        Assert.True((await client.ExecuteAsync(w, ct)).Success);
        await Task.Delay(100, ct);
        var second = await client.ExecuteAsync(w, ct);
        Assert.True(second.Success, second.Message);
        await serverTask;
        listener.Stop();
    }

    private static async Task<string> ReadString(Stream s, CancellationToken ct)
    {
        var h = new byte[3];
        await s.ReadExactlyAsync(h, ct);
        var b = new byte[(h[1] << 8) | h[2]];
        await s.ReadExactlyAsync(b, ct);
        return Encoding.UTF8.GetString(b);
    }
}

/// <summary>A network link from a simulated IEC 61499 device into a project tag, both ways.</summary>
public sealed class NetworkLinkTests : IAsyncLifetime
{
    private readonly IProtocolPlugin _plugin = new Iec61499Plugin();
    private readonly Iec61499Settings _sourceSettings = new() { BindAddress = "127.0.0.1", Port = 0 };
    private readonly Iec61499DataModel _source = new();
    private readonly Iec61499DataModel _target = new();
    private readonly Directory _tags = new();
    private Iec61499Device _device = null!;
    private NetworkLink _link = null!;

    private sealed class Directory : ITagDirectory
    {
        public Dictionary<string, SimTag> Tags { get; } = new(StringComparer.OrdinalIgnoreCase);
        public SimTag? Find(string reference) => Tags.GetValueOrDefault(reference);
    }

    public async ValueTask InitializeAsync()
    {
        _device = new Iec61499Device(_sourceSettings, _source, new ServerContext(new TrafficLog(), new FaultSettings(), new ServerStatistics()));
        await _device.StartAsync(TestContext.Current.CancellationToken);
        var settings = (Iec61499ClientSettings)_plugin.CreateLinkClientSettings(_sourceSettings, "127.0.0.1");
        settings.Port = _device.LocalEndPoint!.Port;
        _link = new NetworkLink(_plugin, "EAE → HMI", settings, _tags);
    }

    public async ValueTask DisposeAsync()
    {
        await _link.StopAsync();
        await _device.DisposeAsync();
    }

    [Fact]
    public async Task ReadWrite_FollowsThePinAndWritesBack()
    {
        var pin = _source.Bind("RES0.PumpCtl.SPEED_SP", TagDataType.Float32, WordOrder.ABCD);
        pin.Write(10f);
        var tag = new SimTag { Name = "Speed", Address = "RES0.Hmi.SPEED", DataType = TagDataType.Float32 };
        tag.Binding = _target.Bind(tag.Address, tag.DataType, WordOrder.ABCD);
        _tags.Tags["HMI/Speed"] = tag;
        _link.AddPoint(new LinkPointDocument { Source = "RES0.PumpCtl.SPEED_SP", DataType = TagDataType.Float32, Target = "HMI/Speed", Direction = LinkDirection.ReadWrite });
        var ct = TestContext.Current.CancellationToken;

        Assert.True(await _link.CycleAsync(ct), _link.LastMessage);
        Assert.Equal(10f, tag.Binding.Read());

        tag.Binding.Write(55.5f);
        Assert.True(await _link.CycleAsync(ct), _link.LastMessage);
        Assert.Equal(55.5f, pin.Read());

        pin.Write(60f);
        await _link.CycleAsync(ct);
        Assert.Equal(60f, tag.Binding.Read());
    }

    [Fact]
    public void LinkWrites_UseLiterals()
    {
        var w = (Iec61499Request)_plugin.CreateLinkWrite(new LinkPoint("RES0.A.NAME", TagDataType.String), "x'y");
        Assert.Equal("'x$'y'", w.Value);
        Assert.Throws<FormatException>(() => _plugin.CreateLinkReads([new LinkPoint("bad", TagDataType.Int32)]));
    }
}
