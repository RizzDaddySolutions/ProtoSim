using System.Net.Sockets;
using ProtoSim.Core.Data;
using ProtoSim.Core.Diagnostics;
using ProtoSim.Core.Protocols;
using ProtoSim.Protocols.ModbusTcp;

namespace ProtoSim.ModbusTcp.Tests;

/// <summary>End-to-end tests: the simulated server talking to a test client over a real loopback socket.</summary>
public sealed class LoopbackTests : IAsyncLifetime
{
    private readonly ModbusServerSettings _serverSettings = new() { BindAddress = "127.0.0.1", Port = 0, UnitIds = "1,5-6" };
    private readonly FaultSettings _faults = new();
    private readonly ServerStatistics _stats = new();
    private readonly TrafficLog _log = new();
    private ModbusDataModel _model = null!;
    private ModbusTcpServer _server = null!;
    private TestModbusClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _model = new ModbusDataModel(_serverSettings);
        _server = new ModbusTcpServer(_serverSettings, _model, new ServerContext(_log, _faults, _stats));
        await _server.StartAsync(TestContext.Current.CancellationToken);
        _client = new TestModbusClient(new TestModbusClientSettings { Port = _server.LocalEndPoint!.Port, ResponseTimeoutMs = 500 });
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _server.DisposeAsync();
    }

    [Fact]
    public async Task WriteThenReadRegisters()
    {
        await _client.WriteMultipleRegistersAsync(1, 100, [10, 20, 30], TestContext.Current.CancellationToken);
        Assert.Equal(new ushort[] { 10, 20, 30 }, await _client.ReadHoldingRegistersAsync(1, 100, 3, TestContext.Current.CancellationToken));
        Assert.Equal((ushort)20, _model.HoldingRegisters.Read(101));
        Assert.True(_stats.Requests >= 2);
    }

    [Fact]
    public async Task CoilsAndDiscreteInputs()
    {
        await _client.WriteMultipleCoilsAsync(1, 0, [true, false, true], TestContext.Current.CancellationToken);
        Assert.Equal(new[] { true, false, true }, await _client.ReadCoilsAsync(1, 0, 3, TestContext.Current.CancellationToken));

        _model.DiscreteInputs.Write(3, 1);
        Assert.Equal(new[] { false, true }, await _client.ReadDiscreteInputsAsync(1, 2, 2, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ExceptionIsReportedToClient()
    {
        var ex = await Assert.ThrowsAsync<ModbusException>(() => _client.ReadHoldingRegistersAsync(1, 0, 200, TestContext.Current.CancellationToken));
        Assert.Equal(ModbusExceptionCode.IllegalDataValue, ex.Code);
        Assert.Equal(1, _stats.Exceptions);
    }

    [Fact]
    public async Task UnservedUnit_GetsGatewayException_OrNothing()
    {
        var ex = await Assert.ThrowsAsync<ModbusException>(() => _client.ReadHoldingRegistersAsync(9, 0, 1, TestContext.Current.CancellationToken));
        Assert.Equal(ModbusExceptionCode.GatewayTargetFailedToRespond, ex.Code);

        await _client.ReadHoldingRegistersAsync(6, 0, 1, TestContext.Current.CancellationToken); // in the 5-6 range

        _serverSettings.UnmatchedUnitBehavior = UnmatchedUnitBehavior.Ignore;
        await Assert.ThrowsAsync<TimeoutException>(() => _client.ReadHoldingRegistersAsync(9, 0, 1, TestContext.Current.CancellationToken));
        _faults.DropResponsePercent = 0;
        Assert.Single(await _client.ReadHoldingRegistersAsync(1, 0, 1, TestContext.Current.CancellationToken)); // client reconnects automatically
    }

    [Fact]
    public async Task FaultInjection_ErrorResponse()
    {
        _faults.ErrorResponsePercent = 100;
        _faults.ErrorCode = 6;
        var ex = await Assert.ThrowsAsync<ModbusException>(() => _client.ReadHoldingRegistersAsync(1, 0, 1, TestContext.Current.CancellationToken));
        Assert.Equal(ModbusExceptionCode.ServerDeviceBusy, ex.Code);
    }

    [Fact]
    public async Task DeviceIdentification()
    {
        var objects = await _client.ReadDeviceIdentificationAsync(1, ct: TestContext.Current.CancellationToken);
        Assert.Equal(7, objects.Count);
        Assert.Equal(_serverSettings.VendorName, objects[0].Value);
        Assert.Equal(_serverSettings.UserApplicationName, objects[6].Value);
    }

    [Fact]
    public async Task TagValues_UseDeviceWordOrder()
    {
        _serverSettings.WordOrder = WordOrder.CDAB;
        // The order passed per tag is ignored: the device setting wins.
        var tag = _model.Bind("HR:50", TagDataType.Float32, WordOrder.ABCD);
        tag.Write(12.5f);
        var words = await _client.ReadHoldingRegistersAsync(1, 50, 2, TestContext.Current.CancellationToken);
        Assert.Equal(12.5f, RegisterCodec.Decode(words, TagDataType.Float32, WordOrder.CDAB));

        // Changing the device setting applies to existing tags at once.
        _serverSettings.WordOrder = WordOrder.ABCD;
        Assert.NotEqual(12.5f, (float)tag.Read());
    }

    [Fact]
    public async Task RemoteWrites_UpdateTags()
    {
        var words = RegisterCodec.Encode(-1, TagDataType.Int32, WordOrder.ABCD)
            .Concat(RegisterCodec.Encode(70000, TagDataType.Int32, WordOrder.ABCD)).ToArray();
        await _client.WriteMultipleRegistersAsync(1, 0, words, TestContext.Current.CancellationToken);
        Assert.Equal(-1, _model.Bind("HR:0", TagDataType.Int32, WordOrder.ABCD).Read());
        Assert.Equal(70000, _model.Bind("HR:2", TagDataType.Int32, WordOrder.ABCD).Read());
    }

    [Fact]
    public async Task InvalidHeader_ClosesConnection()
    {
        using var raw = new TcpClient();
        await raw.ConnectAsync("127.0.0.1", _server.LocalEndPoint!.Port, TestContext.Current.CancellationToken);
        var stream = raw.GetStream();
        await stream.WriteAsync(new byte[] { 0, 1, 0, 9, 0, 6, 1, 3, 0, 0, 0, 1 }, TestContext.Current.CancellationToken); // protocol id 9
        var buffer = new byte[16];
        using var cts = new CancellationTokenSource(2000);
        // Server closes the socket: either a clean FIN (0 bytes) or a reset (unread bytes were pending).
        int n;
        try { n = await stream.ReadAsync(buffer, cts.Token); }
        catch (IOException) { n = 0; }
        Assert.Equal(0, n);
        Assert.Equal(1, _stats.Malformed);
    }

    [Fact]
    public async Task StopAndRestart()
    {
        await _server.StopAsync();
        Assert.Equal(ServerState.Stopped, _server.State);
        await _server.StartAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ServerState.Running, _server.State);
    }
}
