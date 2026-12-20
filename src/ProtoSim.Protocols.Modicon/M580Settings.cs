using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using ProtoSim.Protocols.ModbusTcp;

namespace ProtoSim.Protocols.Modicon;

/// <summary>An emulated Modicon M580: a Modbus TCP server on port 502 (with UMAS), plus the program it runs.</summary>
public sealed class M580Settings : ModbusServerSettings
{
    public M580Settings()
    {
        VendorName = "Schneider Electric";
        ProductCode = "BMEP582040";
        Revision = "v4.10";
        VendorUrl = "https://www.se.com";
        ProductName = "Modicon M580";
        ModelName = "BMEP582040";
        UserApplicationName = "Project";
        // The M580 stores 32-bit values low word first (%MD10 = %MW10 low, %MW11 high).
        WordOrder = ProtoSim.Core.Data.WordOrder.CDAB;
    }

    [Display(Name = "MAST period (ms)", GroupName = "PLC", Order = 50, Description = "Cycle time of the MAST task, which runs the program's MAST sections. 0 runs it cyclically (as fast as possible, with a 1 ms pause).")]
    [Range(0, 10_000)]
    public int MastPeriodMs { get; set; } = 20;

    [Display(Name = "FAST period (ms)", GroupName = "PLC", Order = 51, Description = "Cycle time of the FAST task, for sections assigned to FAST.")]
    [Range(1, 1000)]
    public int FastPeriodMs { get; set; } = 5;

    [Display(Name = "Watchdog (ms)", GroupName = "PLC", Order = 52, Description = "A task that runs longer than this halts the PLC, as on the real controller.")]
    [Range(10, 10_000)]
    public int WatchdogMs { get; set; } = 250;

    [Display(Name = "Run on start", GroupName = "PLC", Order = 53, Description = "Put the program in RUN when the device starts. When off, the device starts in STOP and you press Run on the Program tab.")]
    public bool RunOnStart { get; set; } = true;

    [Display(Name = "Cold start on start", GroupName = "PLC", Order = 54, Description = "Reset every variable to its initial value each time the device starts. When off, values are kept between starts (like a warm restart).")]
    public bool ColdStartOnStart { get; set; }

    [Display(Name = "UMAS", GroupName = "UMAS", Order = 60, Description = "Answer Schneider's UMAS requests (Modbus function code 90), which OFS, Control Expert and the OPC UA Server Expert use to read variables by name. Modbus function codes 1-23 work either way.")]
    public bool UmasEnabled { get; set; } = true;

    [Display(Name = "PLC name", GroupName = "UMAS", Order = 61, Description = "The station name the PLC reports to UMAS clients.")]
    public string PlcName { get; set; } = "M580";

    // ---- The imported program (edited on the Program tab, not here) ----

    [Browsable(false)]
    public string ProgramFileName { get; set; } = string.Empty;

    [Browsable(false)]
    public DateTime? ProgramImportedUtc { get; set; }

    /// <summary>The Control Expert exchange file (.XEF XML) the program was imported from, gzip-compressed and base64-encoded.</summary>
    [Browsable(false)]
    public string ProgramArchive { get; set; } = string.Empty;

    public string ReadProgramXml()
    {
        if (string.IsNullOrEmpty(ProgramArchive)) return string.Empty;
        using var input = new System.IO.Compression.GZipStream(new MemoryStream(Convert.FromBase64String(ProgramArchive)), System.IO.Compression.CompressionMode.Decompress);
        using var reader = new StreamReader(input, System.Text.Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public void WriteProgramXml(string xml)
    {
        using var ms = new MemoryStream();
        using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.SmallestSize, leaveOpen: true))
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(xml);
            gz.Write(bytes);
        }
        ProgramArchive = Convert.ToBase64String(ms.ToArray());
    }
}
