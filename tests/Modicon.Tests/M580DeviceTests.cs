using System.Buffers.Binary;
using System.Net.Sockets;
using ProtoSim.Core.Data;
using ProtoSim.Core.Diagnostics;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;
using ProtoSim.Protocols.Modicon;
using ProtoSim.Protocols.Modicon.Plc;

namespace ProtoSim.Modicon.Tests;

public class M580DeviceTests
{
    private static M580DataModel ImportSample(out PlcImportResult result, M580Settings? settings = null)
    {
        var model = new M580DataModel(settings ?? new M580Settings());
        result = model.ImportProgram("m580-tank-demo.xef", File.ReadAllBytes(TestPlc.SamplePath));
        return model;
    }

    [Fact]
    public void Imports_the_sample_export()
    {
        var model = ImportSample(out var result);
        var status = model.GetStatus();
        Assert.Equal("TankDemo", status.ProjectName);
        Assert.Equal(PlcRunState.Offline, status.State);
        Assert.Equal(2, status.Sections.Count);
        Assert.True(status.Sections[0].Runs, status.Sections[0].Status);
        Assert.False(status.Sections[1].Runs);
        Assert.Contains("FBD", status.Sections[1].Status);

        var level = result.Tags.Single(t => t.Name == "Level");
        Assert.Equal("%MW100", level.Address);
        Assert.Equal(TagDataType.Float32, level.DataType);
        Assert.Contains(result.Tags, t => t.Name == "Motor1.Speed" && t.Address == "Motor1.Speed");
        Assert.Contains(result.Tags, t => t.Name == "Valves[4]");
        Assert.Contains(result.Tags, t => t.Name == "Fill_Timer.ET" && t.DataType == TagDataType.Int32);
        Assert.DoesNotContain(result.Tags, t => t.Name.Contains("__"));
        Assert.DoesNotContain(result.Tags, t => t.Name == "Scaler.Span"); // private DFB variable
        Assert.Equal(80.0, Convert.ToDouble(model.Bind("Level_SP", TagDataType.Float32, WordOrder.CDAB).Read()), 3);
    }

    [Fact]
    public void Program_survives_a_project_round_trip()
    {
        var settings = new M580Settings();
        ImportSample(out _, settings);
        Assert.NotEmpty(settings.ProgramArchive);
        var copy = System.Text.Json.JsonSerializer.Deserialize<M580Settings>(System.Text.Json.JsonSerializer.Serialize(settings))!;
        var model = new M580DataModel(copy);
        Assert.Equal("TankDemo", model.GetStatus().ProjectName);
        Assert.DoesNotContain(model.GetStatus().Warnings, w => w.Contains("couldn't"));
    }

    [Fact]
    public async Task Runs_while_started_and_serves_modbus()
    {
        var settings = new M580Settings { Port = 0, BindAddress = "127.0.0.1", MastPeriodMs = 5, UmasEnabled = true };
        var model = ImportSample(out _, settings);
        var plugin = new M580Plugin();
        await using var server = (M580Server)plugin.CreateServer(settings, model, new ServerContext(new TrafficLog(), new FaultSettings(), new ServerStatistics()));
        await server.StartAsync(TestContext.Current.CancellationToken);
        Assert.Equal(PlcRunState.Running, model.GetStatus().State);

        var start = model.Bind("Start_PB", TagDataType.Bool, WordOrder.CDAB);
        start.Write(true);
        await WaitFor(() => model.GetStatus().Cycles > 20);
        Assert.True((bool)model.Bind("Pump_Run", TagDataType.Bool, WordOrder.CDAB).Read());

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(server.LocalEndPoint!, TestContext.Current.CancellationToken);
        var stream = tcp.GetStream();
        // FC 3, %MW100..101 (Level, REAL low word first)
        var resp = await Exchange(stream, [0x03, 0x00, 100, 0x00, 2]);
        Assert.Equal(0x03, resp[0]);
        float level = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(4)) << 16 | BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(2)));
        Assert.True(level > 0);

        model.Stop();
        Assert.Equal(PlcRunState.Stopped, model.GetStatus().State);
        await server.StopAsync();
        Assert.Equal(PlcRunState.Offline, model.GetStatus().State);
    }

    [Fact]
    public void Tags_accept_modbus_style_addresses()
    {
        var model = new M580DataModel(new M580Settings());
        var b = model.Bind("HR:5", TagDataType.UInt16, WordOrder.CDAB);
        b.Write((ushort)1234);
        Assert.Equal(1234, model.Bind("%MW5", TagDataType.UInt16, WordOrder.CDAB).Read() is ushort u ? u : -1);
        Assert.Throws<FormatException>(() => model.Bind("NoSuchVariable", TagDataType.Int16, WordOrder.CDAB));
    }

    [Fact]
    public void Halts_on_watchdog_and_run_clears_it()
    {
        var model = new M580DataModel(new M580Settings { WatchdogMs = 20 });
        var xef = """
            <FEFExchangeFile><contentHeader name="Loop"/><program><identProgram name="Main" type="section" task="MAST"/>
            <STSource>WHILE TRUE DO x := x + 1; END_WHILE;</STSource></program>
            <dataBlock><variables name="x" typeName="DINT"/></dataBlock></FEFExchangeFile>
            """;
        model.ImportProgram("loop.xef", System.Text.Encoding.UTF8.GetBytes(xef));
        model.GoOnline();
        try
        {
            SpinWait.SpinUntil(() => model.GetStatus().State == PlcRunState.Halted, 2000);
            var status = model.GetStatus();
            Assert.Equal(PlcRunState.Halted, status.State);
            Assert.Contains("Watchdog", status.Error);
        }
        finally { model.GoOffline(); }
    }

    [Fact]
    public void Rejects_binary_project_files_with_a_hint()
    {
        var model = new M580DataModel(new M580Settings());
        var ex = Assert.Throws<FormatException>(() => model.ImportProgram("plant.stu", [1, 2, 3]));
        Assert.Contains("Export project", ex.Message);
    }

    internal static async Task<byte[]> Exchange(NetworkStream stream, byte[] pdu, byte unit = 1)
    {
        var req = new byte[7 + pdu.Length];
        BinaryPrimitives.WriteUInt16BigEndian(req, 7);
        BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(4), (ushort)(pdu.Length + 1));
        req[6] = unit;
        pdu.CopyTo(req, 7);
        await stream.WriteAsync(req);
        var header = new byte[7];
        await stream.ReadExactlyAsync(header);
        int len = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4)) - 1;
        var body = new byte[len];
        await stream.ReadExactlyAsync(body);
        return body;
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (int i = 0; i < 200 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }
}
