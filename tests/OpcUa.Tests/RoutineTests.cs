using ProtoSim.Core.Data;
using ProtoSim.Core.Logic;
using ProtoSim.Core.Project;
using ProtoSim.Core.Simulation;
using ProtoSim.Protocols.OpcUa;

namespace ProtoSim.OpcUa.Tests;

public sealed class RoutineTests(ServerFixture fixture) : IClassFixture<ServerFixture>
{
    private RoutineTemplate Template() => new()
    {
        Name = "Tank",
        PluginId = "opc-ua",
        Settings = ProjectSerializer.ToElement(new OpcUaClientSettings { EndpointUrl = fixture.Url }),
        Parameters = [new LogicParameter { Name = "Unit", Kind = LogicParameterKind.Text }],
        Points =
        [
            new RoutinePoint { Name = "Setpoint", Address = "ns=2;s=Routine{Unit}/Setpoint", DataType = TagDataType.Float64, Input = true },
            new RoutinePoint { Name = "Level", Address = "ns=2;s=Routine{Unit}/Level", DataType = TagDataType.Float64, Output = true },
        ],
    };

    [Fact]
    public async Task InstancesReadAndWriteDirectlyWithIndependentAddressesAndLogic()
    {
        using var set1 = fixture.Model.Bind("Routine1/Setpoint", TagDataType.Float64, WordOrder.ABCD);
        using var level1 = fixture.Model.Bind("Routine1/Level", TagDataType.Float64, WordOrder.ABCD);
        using var set2 = fixture.Model.Bind("Routine2/Setpoint", TagDataType.Float64, WordOrder.ABCD);
        using var level2 = fixture.Model.Bind("Routine2/Level", TagDataType.Float64, WordOrder.ABCD);
        level1.Write(12.5); level2.Write(30.0);
        var template = Template();
        var program = new LogicProgram { Name = "Copy" };
        program.Blocks.Add(new LogicBlock { Id = "read", Type = "TAG_IN", Params = { ["Tag"] = "Level" } });
        program.Blocks.Add(new LogicBlock { Id = "write", Type = "TAG_OUT", Params = { ["Tag"] = "Setpoint" } });
        program.Wires.Add(new LogicWire { FromBlock = "read", FromPort = "Value", ToBlock = "write", ToPort = "In" });
        template.ProgramId = program.Id;
        var first = new RoutineInstance { TemplateId = template.Id, Arguments = { ["Unit"] = "1" } };
        var second = new RoutineInstance { TemplateId = template.Id, Arguments = { ["Unit"] = "2" } };
        await using var a = new RoutineRunner(template, first, new OpcUaPlugin(), program);
        await using var b = new RoutineRunner(template, second, new OpcUaPlugin(), program);

        await a.ScanAsync(TestContext.Current.CancellationToken);
        Assert.Equal(12.5, set1.Read());
        Assert.Equal(0d, set2.Read());
        Assert.Equal("12.5", a.Points.Single(p => p.Definition.Name == "Level").Value);
        await b.ScanAsync(TestContext.Current.CancellationToken);
        Assert.Equal(30.0, set2.Read());
        await a.WriteAsync("Setpoint", "42.5", TestContext.Current.CancellationToken);
        Assert.Equal(42.5, set1.Read());
        await Assert.ThrowsAsync<InvalidOperationException>(() => a.WriteAsync("Level", "8", TestContext.Current.CancellationToken));
        Assert.Equal(12.5, level1.Read());
    }

    [Fact]
    public async Task FailedReadsPreventLogicAndExposePointError()
    {
        using var setpoint = fixture.Model.Bind("Routine3/Setpoint", TagDataType.Float64, WordOrder.ABCD);
        setpoint.Write(7.0);
        var template = Template();
        var program = new LogicProgram();
        program.Blocks.Add(new LogicBlock { Id = "const", Type = "CONST", Params = { ["Value"] = "100" } });
        program.Blocks.Add(new LogicBlock { Id = "out", Type = "TAG_OUT", Params = { ["Tag"] = "Setpoint" } });
        program.Wires.Add(new LogicWire { FromBlock = "const", FromPort = "Out", ToBlock = "out", ToPort = "In" });
        template.ProgramId = program.Id;
        var instance = new RoutineInstance { TemplateId = template.Id, Arguments = { ["Unit"] = "3" } };
        await using var runner = new RoutineRunner(template, instance, new OpcUaPlugin(), program);
        await runner.ScanAsync(TestContext.Current.CancellationToken);
        Assert.Equal(7.0, setpoint.Read());
        Assert.NotNull(runner.Points.Single(p => p.Definition.Name == "Level").Error);
    }

    [Fact]
    public async Task RejectedWritesAreReportedAndDoNotChangeTheEndpoint()
    {
        using var setpoint = fixture.Model.Bind("Routine4/Setpoint", TagDataType.Float64, WordOrder.ABCD);
        using var level = fixture.Model.Bind("Routine4/Level", TagDataType.Float64, WordOrder.ABCD);
        setpoint.RemoteWritable = false;
        setpoint.Write(8.0);
        var template = Template();
        var instance = new RoutineInstance { TemplateId = template.Id, Arguments = { ["Unit"] = "4" } };
        await using var runner = new RoutineRunner(template, instance, new OpcUaPlugin(), null);
        await runner.ScanAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.WriteAsync("Setpoint", "42", TestContext.Current.CancellationToken));
        Assert.Equal(8.0, setpoint.Read());
        await runner.ScanAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Write failed", runner.Points.Single(p => p.Definition.Name == "Setpoint").Error);
        setpoint.RemoteWritable = true;
        await runner.WriteAsync("Setpoint", "42", TestContext.Current.CancellationToken);
        Assert.Equal(42.0, setpoint.Read());
        Assert.Null(runner.Points.Single(p => p.Definition.Name == "Setpoint").Error);
    }

    [Fact]
    public async Task TemplateDefaultsArePassedToLogic()
    {
        using var setpoint = fixture.Model.Bind("Routine5/Setpoint", TagDataType.Float64, WordOrder.ABCD);
        using var level = fixture.Model.Bind("Routine5/Level", TagDataType.Float64, WordOrder.ABCD);
        var template = Template();
        template.Parameters[0].Default = "5";
        template.Parameters.Add(new LogicParameter { Name = "Target", Kind = LogicParameterKind.Text, Default = "23" });
        var program = new LogicProgram { Parameters = [new LogicParameter { Name = "Target", Kind = LogicParameterKind.Number }] };
        program.Blocks.Add(new LogicBlock { Id = "const", Type = "CONST", Params = { ["Value"] = "{Target}" } });
        program.Blocks.Add(new LogicBlock { Id = "out", Type = "TAG_OUT", Params = { ["Tag"] = "Setpoint" } });
        program.Wires.Add(new LogicWire { FromBlock = "const", FromPort = "Out", ToBlock = "out", ToPort = "In" });
        template.ProgramId = program.Id;
        await using var runner = new RoutineRunner(template, new RoutineInstance { TemplateId = template.Id }, new OpcUaPlugin(), program);
        await runner.ScanAsync(TestContext.Current.CancellationToken);
        Assert.Equal(23.0, setpoint.Read());
    }

    [Fact]
    public void DisabledLogicAndWritesToOutputsAreRejectedBeforeConnecting()
    {
        var template = Template();
        var instance = new RoutineInstance { TemplateId = template.Id, Arguments = { ["Unit"] = "1" } };
        var program = new LogicProgram { Enabled = false };
        program.Blocks.Add(new LogicBlock { Type = "TAG_OUT", Params = { ["Tag"] = "Level" } });
        template.ProgramId = program.Id;
        var error = Assert.Throws<InvalidOperationException>(() => new RoutineRunner(template, instance, new OpcUaPlugin(), program));
        Assert.Contains("disabled", error.Message);
        program.Enabled = true;
        error = Assert.Throws<InvalidOperationException>(() => new RoutineRunner(template, instance, new OpcUaPlugin(), program));
        Assert.Contains("logic can write only input points", error.Message);
    }

    [Fact]
    public void EmptyNestedAddressParametersAreRejected()
    {
        var template = Template();
        template.Parameters.Add(new LogicParameter { Name = "Prefix", Kind = LogicParameterKind.Text, Default = "Tank{Unit}" });
        template.Points[0].Address = "ns=2;s={Prefix}/Setpoint";
        var instance = new RoutineInstance { TemplateId = template.Id };
        var error = Assert.Throws<InvalidOperationException>(() => new RoutineRunner(template, instance, new OpcUaPlugin(), null));
        Assert.Contains("parameter 'Unit' has no value", error.Message);
    }

    [Fact]
    public void UnknownParametersAndMissingProgramsAreRejected()
    {
        var template = Template();
        template.Points[0].Address = "ns=2;s={Missing}";
        var instance = new RoutineInstance { TemplateId = template.Id };
        var error = Assert.Throws<InvalidOperationException>(() => new RoutineRunner(template, instance, new OpcUaPlugin(), null));
        Assert.Contains("unknown parameters", error.Message);
        template.ProgramId = "missing";
        error = Assert.Throws<InvalidOperationException>(() => new RoutineRunner(template, instance, new OpcUaPlugin(), null));
        Assert.Contains("logic program", error.Message);
    }
}
