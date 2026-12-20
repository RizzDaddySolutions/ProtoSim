using ProtoSim.Core.Data;
using ProtoSim.Core.Logic;
using ProtoSim.Core.Project;
using ProtoSim.Core.Simulation;

namespace ProtoSim.Core.Tests;

/// <summary>Programs as templates: parameters, instances, the fixed scan rate, migration, and JSON/CSV files.</summary>
public sealed class LogicProgramTests
{
    private sealed class Directory(Dictionary<string, SimTag> tags) : ITagDirectory
    {
        public SimTag? Find(string reference) => tags.GetValueOrDefault(reference);
    }

    private static SimTag AddTag(Dictionary<string, SimTag> tags, NamedTagStore store, string reference, TagDataType type, object? value = null)
    {
        var t = TagFactory.Tag(store, reference, type, value);
        tags[reference] = t;
        return t;
    }

    /// <summary>Starts the pump when the level drops to Low and stops it at High (hysteresis), for any tank.</summary>
    private static LogicProgram PumpProgram()
    {
        var p = new LogicProgram
        {
            Name = "Pump control",
            Parameters =
            [
                new LogicParameter { Name = "Level", Kind = LogicParameterKind.Tag },
                new LogicParameter { Name = "Pump", Kind = LogicParameterKind.Tag },
                new LogicParameter { Name = "Low", Kind = LogicParameterKind.Number, Default = "20" },
                new LogicParameter { Name = "High", Kind = LogicParameterKind.Number, Default = "80" },
            ],
        };
        p.Blocks.Add(new LogicBlock { Id = "level", Type = "TAG_IN", Params = { ["Tag"] = "{Level}" } });
        p.Blocks.Add(new LogicBlock { Id = "hyst", Type = "HYST", Params = { ["On"] = "{Low}", ["Off"] = "{High}" } });
        p.Blocks.Add(new LogicBlock { Id = "pump", Type = "TAG_OUT", Params = { ["Tag"] = "{Pump}" } });
        p.Wires.Add(new LogicWire { FromBlock = "level", FromPort = "Value", ToBlock = "hyst", ToPort = "In" });
        p.Wires.Add(new LogicWire { FromBlock = "hyst", FromPort = "Q", ToBlock = "pump", ToPort = "In" });
        return p;
    }

    private static LogicInstance Tank(LogicProgram p, int n, string? low = null) => new LogicInstance
    {
        Name = $"Tank {n}",
        ProgramId = p.Id,
        Arguments = new(StringComparer.OrdinalIgnoreCase) { ["Level"] = $"Tank {n}/Level", ["Pump"] = $"Pump {n}/Run" },
    }.With(low);

    [Fact]
    public void OneProgramDrivesManyTanks()
    {
        var tags = new Dictionary<string, SimTag>();
        var store = new NamedTagStore();
        var dir = new Directory(tags);
        var program = PumpProgram();
        var levels = new List<SimTag>();
        var pumps = new List<SimTag>();
        for (int n = 1; n <= 20; n++)
        {
            levels.Add(AddTag(tags, store, $"Tank {n}/Level", TagDataType.Float32, n % 2 == 0 ? 10f : 50f));
            pumps.Add(AddTag(tags, store, $"Pump {n}/Run", TagDataType.Bool, false));
        }

        var units = Enumerable.Range(1, 20).Select(n => CompiledProgram.Compile(program, null, Tank(program, n))).ToList();
        foreach (var u in units)
        {
            Assert.Empty(u.Problems);
            u.Scan(dir, 0.1);
        }
        for (int n = 1; n <= 20; n++) Assert.Equal(n % 2 == 0, pumps[n - 1].Binding!.Read()); // low tanks start pumping

        // Each instance keeps its own hysteresis state: tank 2 keeps pumping at 50 (between Low and High), tank 1 stays off.
        levels[1].Binding!.Write(50f);
        foreach (var u in units) u.Scan(dir, 0.1);
        Assert.Equal(true, pumps[1].Binding!.Read());
        Assert.Equal(false, pumps[0].Binding!.Read());
        levels[1].Binding!.Write(85f);
        foreach (var u in units) u.Scan(dir, 0.1);
        Assert.Equal(false, pumps[1].Binding!.Read());
        foreach (var u in units) u.Dispose();
    }

    [Fact]
    public void ParametersFillSettingsAndReportProblems()
    {
        var program = PumpProgram();
        var problems = new List<string>();
        var bound = LogicBinding.Bind(program, Tank(program, 3, low: "35"), problems);
        Assert.Empty(problems);
        Assert.Equal("Tank 3/Level", bound.Blocks[0].Params["Tag"]);
        Assert.Equal("35", bound.Blocks[1].Params["On"]); // argument
        Assert.Equal("80", bound.Blocks[1].Params["Off"]); // default
        Assert.Equal("{Level}", program.Blocks[0].Params["Tag"]); // the program itself is untouched

        // Part of a setting, and literal braces.
        Assert.Equal("Tank 3/Level", LogicBinding.Substitute("{Unit}/Level", new Dictionary<string, string> { ["Unit"] = "Tank 3" }));
        Assert.Equal("{x}", LogicBinding.Substitute("{{x}}", new Dictionary<string, string>()));

        problems.Clear();
        program.Blocks[1].Params["On"] = "{Lo}";
        LogicBinding.Bind(program, new LogicInstance { ProgramId = program.Id, Arguments = { ["High"] = "lots" } }, problems);
        Assert.Contains("Parameter 'Level' has no value", problems);
        Assert.Contains("Parameter 'High': 'lots' is not a number", problems);
        Assert.Contains("No parameter named 'Lo'", problems);

        using var compiled = CompiledProgram.Compile(program, null, new LogicInstance { ProgramId = program.Id });
        Assert.Contains("Parameter 'Pump' has no value", compiled.Problems);
    }

    [Fact]
    public void CommentsAreKeptButNeverRun()
    {
        var program = PumpProgram();
        var note = new LogicBlock { Id = "note", Type = BlockLibrary.CommentType, Width = 260, Height = 120, Label = "Why",
            Params = { ["Text"] = "Starts the pump at {Low}, stops it at {High}.\nSee {Nowhere}, \"quoted\", too." } };
        program.Blocks.Add(note);
        Assert.True(BlockLibrary.Find("comment")!.IsComment);
        Assert.Empty(BlockLibrary.Find("comment")!.Inputs);
        Assert.Empty(BlockLibrary.Find("comment")!.Outputs);

        // An unknown {reference} in a comment isn't a problem, and a comment alone doesn't make a parameter required.
        var instance = new LogicInstance { ProgramId = program.Id, Arguments = { ["Level"] = "T/Level", ["Pump"] = "T/Pump" } };
        var problems = new List<string>();
        var bound = LogicBinding.Bind(program, instance, problems);
        Assert.Empty(problems);
        Assert.DoesNotContain(bound.Blocks, b => b.Id == "note");
        program.Parameters.Add(new LogicParameter { Name = "Nowhere", Kind = LogicParameterKind.Text });
        Assert.False(LogicBinding.UsedBy(program, "Nowhere"));

        using var compiled = CompiledProgram.Compile(program, null, instance);
        Assert.Empty(compiled.Problems);
        Assert.DoesNotContain("note", compiled.Snapshot.Blocks.Keys);

        // Renaming a parameter updates the comment's text too, and the comment survives JSON and CSV.
        LogicBinding.RenameReferences(program, "Low", "Start");
        Assert.StartsWith("Starts the pump at {Start}", note.Params["Text"]);
        var fromCsv = Assert.Single(LogicExchange.FromCsv(LogicExchange.ToProgramCsv([program])).Programs).Blocks.Single(b => b.Id == "note");
        var fromJson = Assert.Single(LogicExchange.FromJson(LogicExchange.ToJson(new LogicPackage { Programs = [program] })).Programs).Blocks.Single(b => b.Id == "note");
        foreach (var back in new[] { fromCsv, fromJson })
        {
            Assert.Equal(note.Params["Text"], back.Params["Text"]);
            Assert.Equal("Why", back.Label);
            Assert.Equal(260, back.Width);
            Assert.Equal(120, back.Height);
        }
    }

    [Fact]
    public void RenamingAParameterUpdatesBlocks()
    {
        var program = PumpProgram();
        program.Blocks[0].Params["Tag"] = "{level}/x {Level}";
        LogicBinding.RenameReferences(program, "Level", "TankLevel");
        Assert.Equal("{TankLevel}/x {TankLevel}", program.Blocks[0].Params["Tag"]);
        Assert.True(LogicBinding.UsedBy(program, "tanklevel"));
        Assert.False(LogicBinding.UsedBy(program, "Level"));
    }

    [Fact]
    public async Task EngineScansEveryInstanceAtTheFixedRate()
    {
        var tags = new Dictionary<string, SimTag>();
        var store = new NamedTagStore();
        var dir = new Directory(tags);
        // Each instance integrates 1 unit per second into its own tag; with a fixed dt the total tracks scans exactly.
        var program = new LogicProgram { Name = "Integrate", Parameters = [new LogicParameter { Name = "Out" }] };
        program.Blocks.Add(new LogicBlock { Id = "one", Type = "CONST", Params = { ["Value"] = "1" } });
        program.Blocks.Add(new LogicBlock { Id = "int", Type = "INTEG", Params = { ["Min"] = "0", ["Max"] = "1000000", ["Initial"] = "0" } });
        program.Blocks.Add(new LogicBlock { Id = "out", Type = "TAG_OUT", Params = { ["Tag"] = "{Out}" } });
        program.Wires.Add(new LogicWire { FromBlock = "one", FromPort = "Out", ToBlock = "int", ToPort = "Rate" });
        program.Wires.Add(new LogicWire { FromBlock = "int", FromPort = "Out", ToBlock = "out", ToPort = "In" });
        var a = AddTag(tags, store, "A/Total", TagDataType.Float64, 0.0);
        var b = AddTag(tags, store, "B/Total", TagDataType.Float64, 0.0);
        var ia = new LogicInstance { Name = "A", ProgramId = program.Id, Arguments = { ["Out"] = "A/Total" } };
        var ib = new LogicInstance { Name = "B", ProgramId = program.Id, Arguments = { ["Out"] = "B/Total" } };
        var off = new LogicInstance { Name = "Off", ProgramId = program.Id, Enabled = false, Arguments = { ["Out"] = "A/Total" } };

        using var engine = new LogicEngine(dir) { ScanMs = 20 };
        engine.Load([program.Clone()], [ia, ib, off]);
        Assert.Null(engine.Snapshot(off.Id));
        engine.Start();
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        await engine.StopAsync();

        var stats = engine.Statistics;
        Assert.InRange(stats.Cycles, 35, 52); // ~50 cycles in a second at 20 ms, allowing for slow CI machines
        // Fixed time step: every cycle adds exactly 0.02 (the first scan sets the initial value).
        Assert.Equal((stats.Cycles - 1) * 0.02, (double)a.Binding!.Read(), 6);
        Assert.Equal((double)a.Binding!.Read(), (double)b.Binding!.Read(), 9);
    }

    [Fact]
    public void ReloadingKeepsEachInstancesState()
    {
        var tags = new Dictionary<string, SimTag>();
        var dir = new Directory(tags);
        var program = new LogicProgram { Name = "Count" };
        program.Blocks.Add(new LogicBlock { Id = "clk", Type = "CLOCK", Params = { ["Period"] = "100", ["Duty"] = "50" } });
        program.Blocks.Add(new LogicBlock { Id = "ctu", Type = "CTU", Params = { ["PV"] = "100" } });
        program.Wires.Add(new LogicWire { FromBlock = "clk", FromPort = "Q", ToBlock = "ctu", ToPort = "CU" });
        var i1 = new LogicInstance { Name = "1", ProgramId = program.Id };
        using var engine = new LogicEngine(dir);
        engine.Load([program], [i1]);
        Assert.NotNull(engine.Snapshot(i1.Id));
        var i2 = new LogicInstance { Name = "2", ProgramId = program.Id };
        engine.Load([program], [i1, i2]);
        Assert.NotNull(engine.Snapshot(i2.Id));
        program.Enabled = false;
        engine.Load([program], [i1, i2]);
        Assert.Null(engine.Snapshot(i1.Id));
    }

    [Fact]
    public void OldProjectsGetOneInstancePerProgram()
    {
        const string json = """
            { "version": 1, "devices": [],
              "logic": [ { "id": "p1", "name": "Fast", "scanMs": 50, "blocks": [], "wires": [] },
                         { "id": "p2", "name": "Slow", "enabled": false, "scanMs": 500, "blocks": [], "wires": [] } ] }
            """;
        var doc = System.Text.Json.JsonSerializer.Deserialize<ProjectDocument>(json, ProjectSerializer.Options)!;
        Assert.Equal(50, doc.LogicScanMs);
        Assert.Equal(["p1", "p2"], doc.LogicInstances.Select(i => i.ProgramId));
        Assert.Equal(["p1", "p2"], doc.LogicInstances.Select(i => i.Id)); // live values keep their keys
        Assert.All(doc.Logic, p => Assert.Null(p.ScanMs));

        // A new file with no instances stays without instances.
        var fresh = System.Text.Json.JsonSerializer.Deserialize<ProjectDocument>(
            """{ "logic": [ { "id": "p1", "name": "A" } ], "logicInstances": [], "logicScanMs": 250 }""", ProjectSerializer.Options)!;
        Assert.Empty(fresh.LogicInstances);
        Assert.Equal(250, fresh.LogicScanMs);

        var empty = System.Text.Json.JsonSerializer.Deserialize<ProjectDocument>("{}", ProjectSerializer.Options)!;
        Assert.Equal(LogicSetup.DefaultScanMs, empty.LogicScanMs);
    }

    [Fact]
    public void ProgramsRoundTripThroughJson()
    {
        var program = PumpProgram();
        program.Blocks[0].Width = 240;
        program.Blocks[0].Height = 100;
        program.Description = "Tank pump, \"auto\" mode";
        var package = LogicExchange.Package([program], [Tank(program, 1), Tank(program, 2, low: "30")]);
        var back = LogicExchange.FromJson(LogicExchange.ToJson(package));

        var p = Assert.Single(back.Programs);
        AssertSame(program, p);
        Assert.Equal(["Tank 1", "Tank 2"], back.Instances.Select(i => i.Name));
        Assert.All(back.Instances, i => Assert.Equal("Pump control", i.Program));
        Assert.Equal("30", back.Instances[1].Arguments["low"]);

        // A single program object, or an array of programs, is accepted too.
        Assert.Single(LogicExchange.FromJson(System.Text.Json.JsonSerializer.Serialize(program, LogicExchange.JsonOptions)).Programs);
        Assert.Single(LogicExchange.FromJson(System.Text.Json.JsonSerializer.Serialize(new[] { program }, LogicExchange.JsonOptions)).Programs);
    }

    [Fact]
    public void ProgramsRoundTripThroughCsv()
    {
        var program = PumpProgram();
        program.Description = "Line one, with a comma\nand \"quotes\"";
        program.Blocks[1].Label = "Level band";
        program.Blocks[1].X = 230;
        program.Blocks[1].Y = 40.5;
        program.Blocks[1].Width = 260;
        program.Blocks[1].Height = 120;
        var csv = LogicExchange.ToProgramCsv([program]);
        Assert.StartsWith("Record,Program,Item,Type,Value,X,Y,Width,Height,Description", csv);
        Assert.Contains("Wire,Pump control,level.Value,,hyst.In", csv);

        var p = Assert.Single(LogicExchange.FromCsv(csv).Programs);
        AssertSame(program, p);
        Assert.Equal(260, p.Blocks[1].Width);
        Assert.Equal(120, p.Blocks[1].Height);
    }

    [Fact]
    public void HandWrittenProgramCsvIsRead()
    {
        // As someone might write it in a spreadsheet: any record order, blank lines, comments.
        const string csv = """
            Record,Program,Item,Type,Value,X,Y,Description
            # A motor that starts on a command
            Parameter,Motor,Cmd,Tag,,,,Start command
            Parameter,Motor,Run,Tag,,,,Running feedback
            Wire,Motor,cmd.Value,,ton.In
            Wire,Motor,ton.Q,,run.In

            Setting,Motor,cmd,Tag,{Cmd}
            Block,Motor,cmd,TAG_IN,,0,0
            Block,Motor,ton,TON,Start delay,200,0
            Setting,Motor,ton,PT,1500
            Block,Motor,run,TAG_OUT,,400,0
            Setting,Motor,run,Tag,{Run}
            """;
        var p = Assert.Single(LogicExchange.FromCsv(csv).Programs);
        Assert.Equal(["Cmd", "Run"], p.Parameters.Select(x => x.Name));
        Assert.Equal(3, p.Blocks.Count);
        Assert.Equal("1500", p.Blocks.Single(b => b.Id == "ton").Params["PT"]);
        Assert.Equal("Start delay", p.Blocks.Single(b => b.Id == "ton").Label);
        using var compiled = CompiledProgram.Compile(p, null, new LogicInstance { Arguments = { ["Cmd"] = "M/Cmd", ["Run"] = "M/Run" } });
        Assert.Empty(compiled.Problems);

        var bad = Assert.Throws<InvalidDataException>(() => LogicExchange.FromCsv("Record,Program,Item\nBlok,Motor,x"));
        Assert.Contains("Row 2", bad.Message);
    }

    [Fact]
    public void InstancesRoundTripThroughCsv()
    {
        var pump = PumpProgram();
        var mixer = new LogicProgram { Name = "Mixer", Parameters = [new LogicParameter { Name = "Speed" }, new LogicParameter { Name = "Low", Kind = LogicParameterKind.Number }] };
        var instances = new List<LogicInstance> { Tank(pump, 1), Tank(pump, 2, low: "30"), new() { Name = "Mixer 1", ProgramId = mixer.Id, Enabled = false, Arguments = { ["Speed"] = "Mixer/Speed", ["Low"] = "5" } } };
        var csv = LogicExchange.ToInstanceCsv([pump, mixer], instances);
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Instance,Program,Enabled,Level,Pump,Low,High,Speed", lines[0]);
        Assert.Equal("Tank 2,Pump control,true,Tank 2/Level,Pump 2/Run,30,,", lines[2]);

        var back = LogicExchange.FromCsv(csv);
        Assert.Equal(3, back.Instances.Count);
        Assert.False(back.Instances[2].Enabled);
        Assert.Equal(new Dictionary<string, string> { ["Speed"] = "Mixer/Speed", ["Low"] = "5" }, back.Instances[2].Arguments);
        Assert.False(back.Instances[0].Arguments.ContainsKey("Low")); // empty cell: use the default
    }

    [Fact]
    public void ImportReplacesProgramsByNameAndUpdatesInstances()
    {
        var existing = PumpProgram();
        var programs = new List<LogicProgram> { existing };
        var instances = new List<LogicInstance> { Tank(existing, 1) };

        // A new version of the program from outside, 20 tanks from a spreadsheet and one row for a program that doesn't exist.
        var updated = PumpProgram();
        updated.Id = "other";
        updated.Description = "v2";
        var package = new LogicPackage { Programs = [updated] };
        for (int n = 1; n <= 20; n++)
            package.Instances.Add(new LogicPackageInstance { Name = $"Tank {n}", Program = "pump CONTROL", Arguments = { ["Level"] = $"T{n}/Level", ["Pump"] = $"P{n}/Run", ["Bogus"] = "x" } });
        package.Instances.Add(new LogicPackageInstance { Name = "Stray", Program = "Nope" });

        var result = LogicExchange.Merge(programs, instances, package);
        Assert.Equal((0, 1, 19, 1), (result.ProgramsAdded, result.ProgramsReplaced, result.InstancesAdded, result.InstancesUpdated));
        var p = Assert.Single(programs);
        Assert.Equal((existing.Id, "v2"), (p.Id, p.Description)); // same id: existing instances follow the new version
        Assert.Equal(20, instances.Count);
        Assert.All(instances, i => Assert.Equal(existing.Id, i.ProgramId));
        Assert.Equal("T1/Level", instances[0].Argument("Level"));
        Assert.Contains(result.Warnings, w => w.Contains("'Stray'"));
        Assert.Contains(result.Warnings, w => w.Contains("'Bogus'"));
        Assert.All(instances, i => Assert.False(i.Arguments.ContainsKey("Bogus")));

        // A program with a new name is added beside the others.
        var copy = PumpProgram();
        copy.Name = "Pump control v3";
        copy.Id = existing.Id; // clashes: gets a new id
        LogicExchange.Merge(programs, instances, new LogicPackage { Programs = [copy] });
        Assert.Equal(2, programs.Count);
        Assert.NotEqual(programs[0].Id, programs[1].Id);
    }

    [Fact]
    public void ParameterValuesCanBuildTagNamesFromOtherParameters()
    {
        // 20 levels named TANK<#>.LEVEL: one Tank Number parameter picks the tank.
        var tags = new Dictionary<string, SimTag>();
        var store = new NamedTagStore();
        for (int n = 1; n <= 20; n++) AddTag(tags, store, $"TANK{n}.LEVEL", TagDataType.Float32, (float)n);
        var dir = new Directory(tags);
        var program = new LogicProgram
        {
            Name = "Tank",
            Parameters =
            [
                new LogicParameter { Name = "Tank Number", Kind = LogicParameterKind.Number },
                new LogicParameter { Name = "Level", Kind = LogicParameterKind.Tag, Default = "TANK{Tank Number}.LEVEL" },
            ],
        };
        program.Blocks.Add(new LogicBlock { Id = "level", Type = "TAG_IN", Params = { ["Tag"] = "{Level}" } });
        program.Blocks.Add(new LogicBlock { Id = "direct", Type = "TAG_IN", Params = { ["Tag"] = "TANK{ Tank Number }.LEVEL" } });

        var i14 = new LogicInstance { Name = "T14", Arguments = { ["Tank Number"] = "14" } };
        var check = LogicBinding.Check(program, i14, dir);
        Assert.True(check.IsOk, check.Describe());
        var level = check.Parameters.Single(p => p.Name == "Level");
        Assert.Equal(("TANK{Tank Number}.LEVEL", "TANK14.LEVEL", true), (level.Text, level.Value, level.FromDefault));

        using (var c = CompiledProgram.Compile(program, null, i14))
        {
            c.Scan(dir, 0.1);
            Assert.Equal(14, c.Snapshot.Blocks["level"].Outputs[0]);
            Assert.Equal(14, c.Snapshot.Blocks["direct"].Outputs[0]);
        }

        // Tank 21 doesn't exist: the parameter and the block that builds the name both say so.
        var bad = LogicBinding.Check(program, new LogicInstance { Arguments = { ["Tank Number"] = "21" } }, dir);
        Assert.False(bad.IsOk);
        Assert.Equal("No tag 'TANK21.LEVEL'", bad.Parameters.Single(p => p.Name == "Level").Problem);
        Assert.Contains("Tag in: no tag 'TANK21.LEVEL'", bad.Problems);

        // Loops are reported instead of hanging.
        var problems = new List<string>();
        var loop = new LogicProgram { Parameters = [new LogicParameter { Name = "A", Default = "{B}" }, new LogicParameter { Name = "B", Default = "x{A}" }] };
        LogicBinding.Values(loop, null, problems);
        Assert.Contains(problems, p => p.Contains("refers to itself"));
    }

    [Fact]
    public void BareTagNamesResolveWhenUnique()
    {
        var store = new NamedTagStore();
        var a = TagFactory.Tag(store, "TANK1.LEVEL", TagDataType.Float32, 1f);
        var b = TagFactory.Tag(store, "Shared", TagDataType.Float32, 1f);
        var c = TagFactory.Tag(store, "Shared", TagDataType.Float32, 2f);
        var map = new Dictionary<string, SimTag>(StringComparer.OrdinalIgnoreCase) { ["Dev1/TANK1.LEVEL"] = a, ["Dev1/Shared"] = b, ["Dev2/Shared"] = c };
        TagNames.AddUnique(map, [a, b, c]);
        Assert.Same(a, map["tank1.level"]);
        Assert.False(map.ContainsKey("Shared")); // two devices have it: the device is needed
    }

    private static void AssertSame(LogicProgram expected, LogicProgram actual)
    {
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.Description, actual.Description);
        Assert.Equal(expected.Enabled, actual.Enabled);
        Assert.Equal(expected.Parameters.Select(p => (p.Name, p.Kind, p.Default, p.Description)), actual.Parameters.Select(p => (p.Name, p.Kind, p.Default, p.Description)));
        Assert.Equal(expected.Blocks.Select(b => (b.Id, b.Type, b.Label, b.X, b.Y, b.Width, b.Height)), actual.Blocks.Select(b => (b.Id, b.Type, b.Label, b.X, b.Y, b.Width, b.Height)));
        for (int i = 0; i < expected.Blocks.Count; i++)
            Assert.Equal(expected.Blocks[i].Params.OrderBy(k => k.Key), actual.Blocks[i].Params.OrderBy(k => k.Key));
        Assert.Equal(expected.Wires.Select(w => (w.FromBlock, w.FromPort, w.ToBlock, w.ToPort)), actual.Wires.Select(w => (w.FromBlock, w.FromPort, w.ToBlock, w.ToPort)));
    }
}

internal static class LogicInstanceTestExtensions
{
    public static LogicInstance With(this LogicInstance i, string? low)
    {
        if (low != null) i.Arguments["Low"] = low;
        return i;
    }
}
