using System.ComponentModel.DataAnnotations;
using ProtoSim.Core.Protocols;

namespace ProtoSim.Protocols.Iec61499;

/// <summary>Settings of a simulated IEC 61499 device (management interface).</summary>
public sealed class Iec61499Settings : ITcpServerSettings
{
    [Display(Name = "Bind Address", GroupName = "Network", Order = 1, Description = "IP address to listen on. 0.0.0.0 = all IPv4 interfaces, :: = all interfaces (dual stack), 127.0.0.1 = local only.")]
    public string BindAddress { get; set; } = "0.0.0.0";

    [Display(Name = "TCP Port", GroupName = "Network", Order = 2, Description = "Management port of the device. 4diac FORTE and FBDK use 61499.")]
    [Range(0, 65535)]
    public int Port { get; set; } = Iec61499Wire.DefaultPort;

    [Display(Name = "Max Connections", GroupName = "Network", Order = 3, Description = "Further connection attempts are refused.")]
    [Range(1, 1000)]
    public int MaxConnections { get; set; } = 16;

    [Display(Name = "Idle Timeout (s)", GroupName = "Network", Order = 4, Description = "Close connections that send nothing for this long. 0 = never.")]
    [Range(0, 86_400)]
    public int IdleTimeoutSeconds { get; set; }

    [Display(Name = "FB Type Name", GroupName = "Device", Order = 10, Description = "Type reported for every FB instance in QUERY responses.")]
    public string FbTypeName { get; set; } = "SIM_FB";

    [Display(Name = "Accept START/STOP/RESET", GroupName = "Device", Order = 11,
        Description = "Answer lifecycle commands with success (they change nothing here). Cleared, they get UNSUPPORTED_CMD.")]
    public bool AcceptLifecycleCommands { get; set; } = true;
}

/// <summary>Settings of the IEC 61499 management client.</summary>
public sealed class Iec61499ClientSettings
{
    [Display(Name = "Host", GroupName = "Target", Order = 1, Description = "IP address or host name of the IEC 61499 runtime (PLC, soft dPAC, 4diac FORTE...).")]
    public string Host { get; set; } = "127.0.0.1";

    [Display(Name = "TCP Port", GroupName = "Target", Order = 2, Description = "Management port of the runtime; 61499 is the usual default.")]
    [Range(1, 65535)]
    public int Port { get; set; } = Iec61499Wire.DefaultPort;

    [Display(Name = "Timeout (ms)", GroupName = "Target", Order = 3)]
    [Range(100, 60_000)]
    public int TimeoutMs { get; set; } = 3000;

}

public enum Iec61499Operation
{
    /// <summary>Read pins through watches (CREATE Watch once, then READ Watches).</summary>
    Read,
    /// <summary>WRITE a value to each pin.</summary>
    Write,
    /// <summary>Fire an event input (WRITE $e).</summary>
    TriggerEvent,
    /// <summary>List the FB instances of a resource (or the resources of the device).</summary>
    QueryFbs,
    /// <summary>Send a raw XML management command.</summary>
    Raw,
}

public sealed class Iec61499Request
{
    [Display(Name = "Operation", GroupName = "Request", Order = 1)]
    public Iec61499Operation Operation { get; set; } = Iec61499Operation.Read;

    [Display(Name = "Pins", GroupName = "Request", Order = 2,
        Description = "Read, Write, Trigger event: Resource.FB.Pin addresses separated by commas, e.g. RES0.PumpCtl.SPEED_SP.")]
    public string Pins { get; set; } = "RES0.PumpCtl.SPEED_SP";

    [Display(Name = "Value", GroupName = "Request", Order = 3, Description = "Write: an IEC 61131-3 literal such as TRUE, 42, 3.5, 'text' or T#500ms.")]
    public string Value { get; set; } = string.Empty;

    [Display(Name = "Force", GroupName = "Request", Order = 4,
        Description = "Write: force the pin (the FB's own logic can't change it until it is unforced). Unforce: write with Force cleared and Unforce ticked.")]
    public bool Force { get; set; }

    [Display(Name = "Unforce", GroupName = "Request", Order = 5, Description = "Write: release a forced pin (sends force=\"false\").")]
    public bool Unforce { get; set; }

    [Display(Name = "Resource", GroupName = "Request", Order = 6,
        Description = "Query FBs and Raw: the resource the command goes to. Empty = the device (Query FBs then lists resources).")]
    public string Resource { get; set; } = "RES0";

    [Display(Name = "XML", GroupName = "Request", Order = 7,
        Description = "Raw: the command, e.g. <Request ID=\"1\" Action=\"QUERY\"><FB Name=\"*\" Type=\"*\"/></Request>. The ID is replaced with the next one.")]
    public string Xml { get; set; } = "<Request ID=\"1\" Action=\"QUERY\"><FB Name=\"*\" Type=\"*\"/></Request>";
}
