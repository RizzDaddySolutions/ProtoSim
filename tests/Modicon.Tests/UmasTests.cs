using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using ProtoSim.Core.Data;
using ProtoSim.Core.Diagnostics;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;
using ProtoSim.Protocols.Modicon;

namespace ProtoSim.Modicon.Tests;

/// <summary>Talks UMAS the way Apache PLC4X's driver does (the public reference for the protocol).</summary>
public class UmasTests
{
    private static M580DataModel Sample()
    {
        var model = new M580DataModel(new M580Settings());
        model.ImportProgram("m580-tank-demo.xef", File.ReadAllBytes(TestPlc.SamplePath));
        return model;
    }

    private static byte[] Umas(M580DataModel model, byte code, params byte[] data)
    {
        var pdu = new byte[3 + data.Length];
        pdu[0] = 0x5A;
        pdu[2] = code;
        data.CopyTo(pdu, 3);
        var r = model.Modbus.CustomFunction!(pdu)!;
        Assert.NotNull(r);
        Assert.Equal(0x5A, r[0]);
        Assert.True(r[2] == 0xFE, $"UMAS 0x{code:X2} refused");
        return r[3..];
    }

    private sealed record Sym(string Name, ushort Type, ushort Block, uint Offset);

    private static List<Sym> ReadSymbols(M580DataModel model)
    {
        var req = new List<byte>();
        req.AddRange(BitConverter.GetBytes((ushort)0xDD02));
        req.Add(0x03);
        req.AddRange(BitConverter.GetBytes(0x0611_0207u));
        req.AddRange(BitConverter.GetBytes((ushort)0xFFFF));
        req.AddRange(BitConverter.GetBytes((ushort)0));
        req.AddRange(BitConverter.GetBytes((ushort)0));
        var b = Umas(model, 0x26, [.. req]);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(5));
        int p = 7;
        var list = new List<Sym>();
        for (int i = 0; i < count; i++)
        {
            ushort type = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(p));
            ushort block = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(p + 2));
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(p + 4));
            p += 10;
            int end = Array.IndexOf(b, (byte)0, p);
            list.Add(new Sym(Encoding.ASCII.GetString(b, p, end - p), type, block, offset));
            p = end + 1;
        }
        return list;
    }

    private static uint ProjectCrc(M580DataModel model)
    {
        var block = Umas(model, 0x20, 0x01, 0x30, 0x00, 0x00, 0x00, 0x00, 0x00, 33, 0x00);
        Assert.Equal(33, BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(1)));
        var content = block.AsSpan(3);
        Assert.Equal(0x0611_0207u, BinaryPrimitives.ReadUInt32LittleEndian(content[5..]));
        return BinaryPrimitives.ReadUInt32LittleEndian(content[9..]) + BinaryPrimitives.ReadUInt32LittleEndian(content[13..]);
    }

    [Fact]
    public void Identification_and_handshake()
    {
        var model = Sample();
        var ident = Umas(model, 0x02);
        int nameLen = ident[22];
        Assert.Equal("M580", Encoding.ASCII.GetString(ident, 23, nameLen));
        var init = Umas(model, 0x01, 0x00);
        Assert.Equal(1024, BinaryPrimitives.ReadUInt16LittleEndian(init));
        var echo = Umas(model, 0x0A, 0x00, 0x54, 0x54);
        Assert.Equal(new byte[] { 0x00, 0x54, 0x54 }, echo);
        foreach (byte sub in new byte[] { 1, 0, 4, 1, 3 }) Umas(model, 0x03, sub);
        Assert.Equal(model.Umas.ProjectCrc, ProjectCrc(model));
    }

    [Fact]
    public void Data_dictionary_lists_variables_and_types()
    {
        var model = Sample();
        var symbols = ReadSymbols(model);
        var sp = symbols.Single(s => s.Name == "Level_SP");
        Assert.Equal(8, sp.Type);   // REAL
        Assert.Equal(1, sp.Block);  // unlocated
        var level = symbols.Single(s => s.Name == "Level");
        Assert.Equal(2, level.Block);   // %MW
        Assert.Equal(200u, level.Offset);
        var motor = symbols.Single(s => s.Name == "Motor1");
        Assert.True(motor.Type >= 0x1A);

        // DD02 for the structure: its members.
        var req = new List<byte>();
        req.AddRange(BitConverter.GetBytes((ushort)0xDD02));
        req.Add(0x03);
        req.AddRange(BitConverter.GetBytes(0x0611_0207u));
        req.AddRange(BitConverter.GetBytes(motor.Type));
        req.AddRange(BitConverter.GetBytes((ushort)0));
        req.AddRange(BitConverter.GetBytes((ushort)0));
        var def = Umas(model, 0x26, [.. req]);
        Assert.NotEqual(0x04, def[0]);
        Assert.Equal(3, BinaryPrimitives.ReadUInt16LittleEndian(def.AsSpan(5)));
        Assert.Contains("Speed", Encoding.ASCII.GetString(def));

        // DD03: the type names.
        var dd3 = new List<byte>();
        dd3.AddRange(BitConverter.GetBytes((ushort)0xDD03));
        dd3.Add(0x03);
        dd3.AddRange(BitConverter.GetBytes(0x0611_0207u));
        dd3.AddRange(BitConverter.GetBytes((ushort)0));
        dd3.AddRange(BitConverter.GetBytes((ushort)0));
        var types = Umas(model, 0x26, [.. dd3]);
        Assert.Contains("T_Motor", Encoding.ASCII.GetString(types));
    }

    [Fact]
    public void Reads_and_writes_variables_by_dictionary_address()
    {
        var model = Sample();
        uint crc = ProjectCrc(model);
        var sp = ReadSymbols(model).Single(s => s.Name == "Level_SP");

        var read = new List<byte>();
        read.AddRange(BitConverter.GetBytes(crc));
        read.Add(1);
        read.Add(0x03);                                    // scalar, 4 bytes
        read.AddRange(BitConverter.GetBytes(sp.Block));
        read.Add(0x01);
        read.AddRange(BitConverter.GetBytes((ushort)(sp.Offset >> 8)));
        read.Add((byte)(sp.Offset & 0xFF));
        var value = Umas(model, 0x22, [.. read]);
        Assert.Equal(80.0f, BinaryPrimitives.ReadSingleLittleEndian(value));

        var write = new List<byte>();
        write.AddRange(BitConverter.GetBytes(crc));
        write.Add(1);
        write.Add(0x03);
        write.AddRange(BitConverter.GetBytes(sp.Block));
        write.AddRange(BitConverter.GetBytes((ushort)(sp.Offset & 0xFFFF)));
        write.AddRange(BitConverter.GetBytes((ushort)(sp.Offset >> 16)));
        write.AddRange(BitConverter.GetBytes(91.5f));
        Umas(model, 0x23, [.. write]);
        Assert.Equal(91.5f, (float)model.Bind("Level_SP", TagDataType.Float32, WordOrder.CDAB).Read());

        // Monitoring: register and read in one request.
        var mon = new List<byte> { 0x00, 0x00, 0x01, 0x09, 0x00 };
        mon.AddRange(BitConverter.GetBytes(sp.Block));
        mon.AddRange(BitConverter.GetBytes((ushort)sp.Offset));
        var monitored = Umas(model, 0x50, [.. mon]);
        Assert.Equal(91.5f, BinaryPrimitives.ReadSingleLittleEndian(monitored));
    }

    [Fact]
    public async Task Large_umas_frames_pass_through_the_tcp_server()
    {
        var settings = new M580Settings { Port = 0, BindAddress = "127.0.0.1" };
        var model = new M580DataModel(settings);
        await using var server = new M580Server(settings, model, new ServerContext(new TrafficLog(), new FaultSettings(), new ServerStatistics()));
        await server.StartAsync(TestContext.Current.CancellationToken);
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(server.LocalEndPoint!, TestContext.Current.CancellationToken);
        var payload = new byte[1021];
        for (int i = 1; i < payload.Length; i++) payload[i] = 0x54;
        var resp = await M580DeviceTests.Exchange(tcp.GetStream(), [0x5A, 0x00, 0x0A, .. payload]);
        Assert.Equal(0xFE, resp[2]);
        Assert.Equal(payload.Length, resp.Length - 3);

        settings.UmasEnabled = false;
        var refused = await M580DeviceTests.Exchange(tcp.GetStream(), [0x5A, 0x00, 0x02]);
        Assert.Equal(0xDA, refused[0]); // Illegal function when UMAS is off
    }

    [Fact]
    public void Start_and_stop_from_umas()
    {
        var model = Sample();
        model.GoOnline();
        try
        {
            Umas(model, 0x41);
            Assert.Equal(PlcRunState.Stopped, model.GetStatus().State);
            Umas(model, 0x40);
            Assert.Equal(PlcRunState.Running, model.GetStatus().State);
        }
        finally { model.GoOffline(); }
    }
}
