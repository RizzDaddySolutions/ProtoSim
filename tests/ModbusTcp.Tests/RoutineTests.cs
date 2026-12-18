using ProtoSim.Core.Data;
using ProtoSim.Core.Diagnostics;
using ProtoSim.Core.Logic;
using ProtoSim.Core.Project;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;
using ProtoSim.Protocols.ModbusTcp;

namespace ProtoSim.ModbusTcp.Tests;

public sealed class RoutineTests
{
    [Fact]
    public async Task ManualAddressesReadAndWriteWithoutProjectDevices()
    {
        var settings = new ModbusServerSettings { BindAddress = "127.0.0.1", Port = 0 };
        var data = new ModbusDataModel(settings);
        await using var server = new ModbusTcpServer(settings, data, new ServerContext(new TrafficLog(), new FaultSettings(), new ServerStatistics()));
        await server.StartAsync(TestContext.Current.CancellationToken);
        var client = new ModbusClientSettings { Host = "127.0.0.1", Port = server.LocalEndPoint!.Port };
        var template = new RoutineTemplate
        {
            PluginId = "modbus-tcp", Settings = ProjectSerializer.ToElement(client),
            Parameters = [new LogicParameter { Name = "Register", Kind = LogicParameterKind.Text, Default = "4" }],
            Points =
            [
                new RoutinePoint { Name = "Input", Address = "HR:{Register}", DataType = TagDataType.UInt16, Input = true },
                new RoutinePoint { Name = "Output", Address = "IR:0", DataType = TagDataType.UInt16, Output = true },
            ],
        };
        data.InputRegisters.Write(0, 123);
        var instance = new RoutineInstance { TemplateId = template.Id };
        await using var runner = new RoutineRunner(template, instance, new ModbusTcpPlugin(), null);
        await runner.ScanAsync(TestContext.Current.CancellationToken);
        Assert.Equal("123", runner.Points.Single(p => p.Definition.Name == "Output").Value);
        await runner.WriteAsync("Input", "55", TestContext.Current.CancellationToken);
        Assert.Equal((ushort)55, data.HoldingRegisters.Read(4));
        var readOnly = new RoutineTemplate
        {
            PluginId = "modbus-tcp", Settings = template.Settings,
            Points = [new RoutinePoint { Name = "Bad", Address = "IR:0", DataType = TagDataType.UInt16, Input = true }],
        };
        var error = Assert.Throws<InvalidOperationException>(() => new RoutineRunner(readOnly,
            new RoutineInstance { TemplateId = readOnly.Id }, new ModbusTcpPlugin(), null));
        Assert.Contains("cannot be written", error.Message);
    }
}
