using ProtoSim.Protocols.Modicon.Plc;

namespace ProtoSim.Modicon.Tests;

public class StRuntimeTests
{
    [Fact]
    public void Arithmetic_wraps_to_the_declared_type()
    {
        var plc = TestPlc.Build("a := a + 1; b := 7 / 2; r := 7.0 / 2.0; w := NOT w;",
            ("a", "INT", null, "32767"), ("b", "INT", null, null), ("r", "REAL", null, null), ("w", "WORD", null, null));
        plc.Scan();
        Assert.Equal(-32768, plc.Get("a").I);
        Assert.Equal(3, plc.Get("b").I);
        Assert.Equal(3.5, plc.Get("r").R, 5);
        Assert.Equal(0xFFFF, plc.Get("w").I);
    }

    [Fact]
    public void Control_statements_run()
    {
        var plc = TestPlc.Build("""
            sum := 0;
            FOR i := 1 TO 10 BY 1 DO
                IF i MOD 2 = 0 THEN sum := sum + i; ELSIF i = 5 THEN sum := sum + 100; ELSE ; END_IF;
            END_FOR;
            n := 0;
            WHILE n < 5 DO n := n + 1; IF n = 3 THEN EXIT; END_IF; END_WHILE;
            REPEAT m := m + 2; UNTIL m >= 6 END_REPEAT;
            CASE sel OF
                1, 2: c := 10;
                3..5: c := 20;
            ELSE
                c := 99;
            END_CASE;
            """,
            ("sum", "DINT", null, null), ("i", "INT", null, null), ("n", "INT", null, null), ("m", "INT", null, null),
            ("sel", "INT", null, "4"), ("c", "INT", null, null));
        plc.Scan();
        Assert.Equal(130, plc.Get("sum").I);
        Assert.Equal(3, plc.Get("n").I);
        Assert.Equal(6, plc.Get("m").I);
        Assert.Equal(20, plc.Get("c").I);
    }

    [Fact]
    public void Located_variables_share_modbus_memory()
    {
        var plc = TestPlc.Build("lvl := 12.5; cnt := 70000; %MW10 := 42; flag := TRUE; %MW20.3 := TRUE;",
            ("lvl", "REAL", "%MW100", null), ("cnt", "DINT", "%MW110", null), ("flag", "EBOOL", "%M5", null));
        plc.Scan();
        // REAL 12.5 = 0x41480000, low word first.
        Assert.Equal(0x0000, plc.Modbus.HoldingRegisters.Read(100));
        Assert.Equal(0x4148, plc.Modbus.HoldingRegisters.Read(101));
        Assert.Equal(70000 & 0xFFFF, plc.Modbus.HoldingRegisters.Read(110));
        Assert.Equal(1, plc.Modbus.HoldingRegisters.Read(111));
        Assert.Equal(42, plc.Modbus.HoldingRegisters.Read(10));
        Assert.Equal(1, plc.Modbus.Coils.Read(5));
        Assert.Equal(8, plc.Modbus.HoldingRegisters.Read(20));
        // Function code 4 / 2 see the same memory on a Modicon.
        Assert.Same(plc.Modbus.HoldingRegisters, plc.Modbus.InputRegisters);
        Assert.Same(plc.Modbus.Coils, plc.Modbus.DiscreteInputs);
    }

    [Fact]
    public void Timers_counters_and_edges()
    {
        var plc = TestPlc.Build("""
            T1(IN := go, PT := T#40ms);
            done := T1.Q;
            E1(CLK := go);
            IF E1.Q THEN starts := starts + 1; END_IF;
            C1(CU := go, R := FALSE, PV := 3);
            """,
            ("go", "BOOL", null, null), ("done", "BOOL", null, null), ("T1", "TON", null, null),
            ("E1", "R_TRIG", null, null), ("starts", "INT", null, null), ("C1", "CTU", null, null));
        plc.Scan();
        Assert.False(plc.Get("done").AsBool);
        plc.Set("go", Val.True);
        plc.Scan(3);
        Assert.Equal(1, plc.Get("starts").I);
        Assert.Equal(1, plc.Get("C1.CV").I);
        Assert.False(plc.Get("done").AsBool);
        Thread.Sleep(60);
        plc.Scan();
        Assert.True(plc.Get("done").AsBool);
        Assert.Equal(40, plc.Get("T1.ET").I);
    }

    [Fact]
    public void Arrays_structures_and_bits()
    {
        var src = new PlcProjectSource();
        src.Ddts.Add(new DdtSource("T_Pump", [new VarSource("On", "BOOL", null, "", null), new VarSource("Speed", "REAL", null, "", "1.5")], null));
        src.Variables.Add(new VarSource("P", "ARRAY[0..2] OF T_Pump", null, "", null));
        src.Variables.Add(new VarSource("W", "WORD", null, "", null));
        src.Variables.Add(new VarSource("Grid", "ARRAY[1..2, 1..3] OF INT", null, "", null));
        src.Variables.Add(new VarSource("idx", "INT", null, "", "5"));
        src.Sections.Add(new SectionSource("Main", "MAST", "ST", "P[1].On := TRUE; P[2].Speed := P[1].Speed * 2.0; W.4 := TRUE; Grid[2,3] := 7; P[idx].Speed := 9.0;", false));
        var modbus = new ProtoSim.Protocols.ModbusTcp.ModbusDataModel(new ProtoSim.Protocols.Modicon.M580Settings(), true);
        PlcRuntime rt;
        lock (modbus.Sync) { rt = new PlcRuntime(src, modbus); rt.ApplyInitialValues(); }
        var plc = (rt, modbus);
        plc.Scan();
        Assert.True(plc.Get("P[1].On").AsBool);
        Assert.Equal(3.0, plc.Get("P[2].Speed").R, 5);
        Assert.Equal(16, plc.Get("W").I);
        Assert.True(plc.Get("W.4").AsBool);
        Assert.Equal(7, plc.Get("Grid[2,3]").I);
        // Index out of range sets %S20 instead of writing elsewhere.
        Assert.True(plc.Get("%S20").AsBool);
    }

    [Fact]
    public void Dfb_body_runs_per_instance()
    {
        var src = new PlcProjectSource();
        src.Dfbs.Add(new DfbSource("FB_Add",
            [(new VarSource("A", "INT", null, "", null), FbParameterKind.Input), (new VarSource("Q", "INT", null, "", null), FbParameterKind.Output),
             (new VarSource("Total", "DINT", null, "", null), FbParameterKind.Private)],
            [new SectionSource("Body", "FB_Add", "ST", "Total := Total + A; Q := DINT_TO_INT(Total);", false)]));
        src.Variables.Add(new VarSource("F1", "FB_Add", null, "", null));
        src.Variables.Add(new VarSource("F2", "FB_Add", null, "", null));
        src.Variables.Add(new VarSource("out1", "INT", null, "", null));
        src.Sections.Add(new SectionSource("Main", "MAST", "ST", "F1(A := 2, Q => out1); F2(A := 10);", false));
        var modbus = new ProtoSim.Protocols.ModbusTcp.ModbusDataModel(new ProtoSim.Protocols.Modicon.M580Settings(), true);
        PlcRuntime rt;
        lock (modbus.Sync) { rt = new PlcRuntime(src, modbus); rt.ApplyInitialValues(); }
        Assert.Empty(rt.Warnings);
        var plc = (rt, modbus);
        plc.Scan(3);
        Assert.Equal(6, plc.Get("out1").I);
        Assert.Equal(30, plc.Get("F2.Q").I);
    }

    [Fact]
    public void Endless_loop_trips_the_watchdog()
    {
        var plc = TestPlc.Build("WHILE TRUE DO x := x + 1; END_WHILE;", ("x", "DINT", null, null));
        plc.Runtime.WatchdogMs = 50;
        var ex = Assert.Throws<PlcHaltException>(() => plc.Scan());
        Assert.Contains("Watchdog", ex.Message);
    }

    [Fact]
    public void Compile_errors_name_the_line_and_skip_the_section()
    {
        var src = new PlcProjectSource();
        src.Variables.Add(new VarSource("x", "INT", null, "", null));
        src.Sections.Add(new SectionSource("Bad", "MAST", "ST", "x := 1;\nx := y + 1;", false));
        src.Sections.Add(new SectionSource("Ladder", "MAST", "LD", "<LDSource/>", false));
        var modbus = new ProtoSim.Protocols.ModbusTcp.ModbusDataModel(new ProtoSim.Protocols.Modicon.M580Settings(), true);
        PlcRuntime rt;
        lock (modbus.Sync) rt = new PlcRuntime(src, modbus);
        Assert.False(rt.Sections[0].Runs);
        Assert.Contains("Line 2", rt.Sections[0].Status);
        Assert.Contains("y", rt.Sections[0].Status);
        Assert.False(rt.Sections[1].Runs);
        Assert.Contains("Ladder", rt.Sections[1].Status);
    }

    [Fact]
    public void Literals_and_conversions()
    {
        var plc = TestPlc.Build("""
            a := 16#FF + 2#1010 + 8#17;
            t := T#1m30s500ms;
            r := INT_TO_REAL(a) / 4.0;
            n := REAL_TO_INT(2.5);
            s := CONCAT('Tank', ' 1');
            l := LEN(s);
            k := LIMIT(0, 150, 100);
            """,
            ("a", "INT", null, null), ("t", "TIME", null, null), ("r", "REAL", null, null), ("n", "INT", null, null),
            ("s", "STRING", null, null), ("l", "INT", null, null), ("k", "INT", null, null));
        plc.Scan();
        Assert.Equal(255 + 10 + 15, plc.Get("a").I);
        Assert.Equal(90_500, plc.Get("t").I);
        Assert.Equal(70.0, plc.Get("r").R, 5);
        Assert.Equal(3, plc.Get("n").I);
        Assert.Equal("Tank 1", plc.Get("s").AsString);
        Assert.Equal(6, plc.Get("l").I);
        Assert.Equal(100, plc.Get("k").I);
    }
}
