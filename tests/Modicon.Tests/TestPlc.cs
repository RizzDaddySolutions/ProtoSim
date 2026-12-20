using ProtoSim.Protocols.Modicon;
using ProtoSim.Protocols.Modicon.Plc;
using ProtoSim.Protocols.ModbusTcp;

namespace ProtoSim.Modicon.Tests;

/// <summary>Builds small programs and runs them without a network.</summary>
internal static class TestPlc
{
    public static string SamplePath => Path.Combine(AppContext.BaseDirectory, "m580-tank-demo.xef");

    public static (PlcRuntime Runtime, ModbusDataModel Modbus) Build(string st, params (string Name, string Type, string? Address, string? Init)[] vars)
    {
        var src = new PlcProjectSource { ProjectName = "Test" };
        foreach (var v in vars) src.Variables.Add(new VarSource(v.Name, v.Type, v.Address, "", v.Init));
        src.Sections.Add(new SectionSource("Main", "MAST", "ST", st, false));
        var modbus = new ModbusDataModel(new M580Settings(), aliasInputs: true);
        PlcRuntime rt;
        lock (modbus.Sync)
        {
            rt = new PlcRuntime(src, modbus);
            rt.ApplyInitialValues();
        }
        var errors = rt.Sections.Where(s => !s.Runs).Select(s => s.Status).Concat(rt.Warnings).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return (rt, modbus);
    }

    public static void Scan(this (PlcRuntime Runtime, ModbusDataModel Modbus) plc, int cycles = 1)
    {
        for (int i = 0; i < cycles; i++)
            lock (plc.Modbus.Sync) plc.Runtime.RunTask("MAST", 20);
    }

    public static Val Get(this (PlcRuntime Runtime, ModbusDataModel Modbus) plc, string path)
    {
        lock (plc.Modbus.Sync)
        {
            Assert.True(plc.Runtime.TryResolve(path, out var loc, out var t), $"{path} doesn't resolve");
            return Mem.Read(loc, (ElementaryType)t);
        }
    }

    public static void Set(this (PlcRuntime Runtime, ModbusDataModel Modbus) plc, string path, Val v)
    {
        lock (plc.Modbus.Sync)
        {
            Assert.True(plc.Runtime.TryResolve(path, out var loc, out var t));
            Mem.Write(loc, (ElementaryType)t, Mem.Coerce(v, (ElementaryType)t));
        }
    }
}
