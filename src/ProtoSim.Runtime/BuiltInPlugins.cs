using ProtoSim.Core.Protocols;
using ProtoSim.Protocols.Bacnet;
using ProtoSim.Protocols.Dnp3;
using ProtoSim.Protocols.ModbusTcp;
using ProtoSim.Protocols.Modicon;
using ProtoSim.Protocols.Mqtt;
using ProtoSim.Protocols.MTConnect;
using ProtoSim.Protocols.OpcUa;
using ProtoSim.Protocols.Rest;
using ProtoSim.Protocols.Script;
using ProtoSim.Protocols.Iec61499;
using ProtoSim.Protocols.Snmp;
using ProtoSim.Protocols.SparkplugB;

namespace ProtoSim.Runtime;

public static class BuiltInPlugins
{
    /// <summary>The same protocols as the desktop app, plus external plugins from <paramref name="pluginDirectory"/>.</summary>
    public static PluginCatalog CreateCatalog(string? pluginDirectory, out IReadOnlyList<string> errors)
    {
        var catalog = new PluginCatalog();
        catalog.Register(new ModbusTcpPlugin());
        catalog.Register(new ModbusRtuSerialPlugin());
        catalog.Register(new ModbusRtuOverTcpPlugin());
        catalog.Register(new M580Plugin());
        catalog.Register(new OpcUaPlugin());
        catalog.Register(new MqttPlugin());
        catalog.Register(new Dnp3Plugin());
        catalog.Register(new BacnetPlugin());
        catalog.Register(new SnmpPlugin());
        catalog.Register(new Iec61499Plugin());
        catalog.Register(new MtcPlugin());
        catalog.Register(new ScriptPlugin());
        catalog.Register(new RestPlugin());
        catalog.Register(new SparkplugPlugin());
        errors = pluginDirectory != null && Directory.Exists(pluginDirectory) ? catalog.LoadFromDirectory(pluginDirectory) : [];
        return catalog;
    }
}
