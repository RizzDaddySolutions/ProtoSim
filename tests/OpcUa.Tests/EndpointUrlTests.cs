using ProtoSim.Protocols.OpcUa;

namespace ProtoSim.OpcUa.Tests;

public class EndpointUrlTests
{
    [Theory]
    [InlineData("localhost", 4840, "", null, "opc.tcp://localhost:4840")]
    [InlineData("localhost", 4840, "", "sim.plant.local", "opc.tcp://sim.plant.local:4840")]
    [InlineData("127.0.0.1", 4841, "ProtoSim", "sim.plant.local", "opc.tcp://sim.plant.local:4841/ProtoSim")]
    [InlineData("0.0.0.0", 4840, "/ua", "10.0.0.5", "opc.tcp://10.0.0.5:4840/ua")]
    [InlineData("", 4840, "", null, "opc.tcp://localhost:4840")]
    [InlineData("plc-sim", 4840, "", "sim.plant.local", "opc.tcp://plc-sim:4840")]
    [InlineData("localhost", 4840, "", "127.0.0.1", "opc.tcp://localhost:4840")]
    [InlineData("::", 4840, "", "fe80::1", "opc.tcp://[fe80::1]:4840")]
    public void Client_endpoint_replaces_local_only_hosts(string host, int port, string path, string? serverHost, string expected)
    {
        var settings = new OpcUaServerSettings { HostName = host, Port = port, EndpointPath = path };
        Assert.Equal(expected, new OpcUaPlugin().ClientEndpoint(settings, serverHost));
    }
}
