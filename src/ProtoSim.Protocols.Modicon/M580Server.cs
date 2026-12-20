using ProtoSim.Core.Protocols;
using ProtoSim.Protocols.ModbusTcp;

namespace ProtoSim.Protocols.Modicon;

/// <summary>The emulated M580 while it runs: the Modbus TCP server (which also carries UMAS) and the program scan.</summary>
public sealed class M580Server : IProtocolServer
{
    private readonly M580DataModel _model;
    private readonly ModbusTcpServer _modbus;

    public M580Server(M580Settings settings, M580DataModel model, ServerContext context)
    {
        _model = model;
        // UMAS frames are larger than standard Modbus ones.
        _modbus = new ModbusTcpServer(settings, model.Modbus, context, maxPduLength: Umas.UmasServer.MaxFrameSize + 16);
        _modbus.StateChanged += (_, _) => StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public ServerState State => _modbus.State;
    public string? LastError => _modbus.LastError;
    public event EventHandler? StateChanged;

    /// <summary>Actual endpoint once started (useful when Port = 0).</summary>
    public System.Net.IPEndPoint? LocalEndPoint => _modbus.LocalEndPoint;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _modbus.StartAsync(cancellationToken);
        _model.GoOnline();
    }

    public async Task StopAsync()
    {
        _model.GoOffline();
        await _modbus.StopAsync();
    }

    public IReadOnlyList<ConnectionInfo> GetConnections() => _modbus.GetConnections();
    public void DropConnection(long connectionId) => _modbus.DropConnection(connectionId);

    public async ValueTask DisposeAsync()
    {
        _model.GoOffline();
        await _modbus.DisposeAsync();
    }
}
