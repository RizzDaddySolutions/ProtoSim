using System.Linq;
using ProtoSim.App.ViewModels;
using ProtoSim.Core.Data;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;
using ProtoSim.Protocols.OpcUa;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

var plugin = new OpcUaPlugin();
using var engine = new SimulationEngine();
var device = new DeviceViewModel(plugin, "Test", plugin.CreateServerSettings([]), engine);
var a = device.AddTag(new SimTag { Name = "Pump", Address = "A", Description = "pressure" });
var b = device.AddTag(new SimTag { Name = "Valve", Address = "B", Description = "flow" });
Check(device.AllVisibleWritable == false && device.AllVisibleSimulated == false, "initial state");
a.Tag.Writable = true;
a.Tag.Simulation.Enabled = true;
Check(device.AllVisibleWritable == null && device.AllVisibleSimulated == null, "mixed state");
device.TagFilter = " PRESSURE ";
Check(device.FilteredTags.Cast<object>().Count() == 1 && device.AllVisibleWritable == true, "description filter");
device.SetVisibleWritable(false);
device.SetVisibleSimulated(false);
Check(!a.Tag.Writable && !a.Tag.Simulation.Enabled && !b.Tag.Writable && !b.Tag.Simulation.Enabled, "filtered bulk clear");
device.SetVisibleWritable(true);
device.SetVisibleSimulated(true);
Check(a.Tag.Writable && a.Tag.Simulation.Enabled && !b.Tag.Writable && !b.Tag.Simulation.Enabled, "filtered bulk set");
Check(a.Tag.Simulation.Kind == SimulationKind.None, "writeable preserves simulation rule");
a.Tag.Description = "other";
Check(!device.HasVisibleTags && !device.FilteredTags.Cast<object>().Any(), "updated filter and empty state");
device.TagFilter = "";
Check(device.AllVisibleWritable == null && device.AllVisibleSimulated == null, "clear filter");
device.RemoveTags([a]);
Check(device.AllVisibleWritable == false && device.AllVisibleSimulated == false, "removal updates state");
var client = new ClientViewModel(plugin, "Client", plugin.CreateClientSettings(), plugin.CreateClientRequest(), new ProjectTagDirectory());
client.Results.Add(new ClientResultRow("ns=2;s=Pump", "Good · Float", "12.5"));
client.Results.Add(new ClientResultRow("ns=2;s=Valve", "Good · Double", "5"));
client.ResultFilter = "pump";
Check(client.FilteredResults.Cast<object>().Count() == 1 && client.Results.Count == 2, "client filtering preserves results");
client.ResultFilter = "double";
Check(client.FilteredResults.Cast<ClientResultRow>().Single().Address.Contains("Valve"), "client raw filter");
client.ResultFilter = "";
Check(client.FilteredResults.Cast<object>().Count() == 2, "client filter cleared");
Console.WriteLine("Tag grid and client result checks passed.");
