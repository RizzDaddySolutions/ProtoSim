using System.Net;
using ProtoSim.Remote.Contracts;
using ProtoSim.Runtime;
using ProtoSim.Server;

// protosim-server [run] [--home DIR] [--port N]   runs the simulator and its configuration API
// protosim-server info [--home DIR]               prints what the desktop app needs to connect
// protosim-server new-token [--home DIR]          replaces the access token (restart the service afterwards)

string? home = null;
int? port = null;
var command = "run";
var rest = new List<string>();
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--home" when i + 1 < args.Length: home = args[++i]; break;
        case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p): port = p; i++; break;
        case "run" or "info" or "new-token" or "help" or "--help" or "-h" when i == 0: command = args[i]; break;
        default: rest.Add(args[i]); break;
    }
}

if (command is "help" or "--help" or "-h")
{
    Console.WriteLine("""
        ProtoSim server: runs a ProtoSim project without a user interface; configure it from the ProtoSim desktop app (File > Connect to server).

          protosim-server [run] [--home DIR] [--port N]   run the simulator and its configuration API
          protosim-server info [--home DIR]               show the address, access token and certificate fingerprint
          protosim-server new-token [--home DIR]          replace the access token (restart the service afterwards)

        The home folder holds server.json, the project (project.psim), the HTTPS certificate and held tag values.
        It is --home, else $PROTOSIM_HOME, else a folder under your user profile.
        """);
    return 0;
}

var config = ServerConfig.LoadOrCreate(ServerConfig.ResolveHome(home));
if (port is { } overridePort) config.Port = overridePort;

if (command == "new-token")
{
    config.Token = ServerConfig.NewToken();
    config.Save();
    Console.WriteLine($"New access token: {config.Token}");
    Console.WriteLine("Restart the server (e.g. sudo systemctl restart protosim) for it to take effect.");
    return 0;
}

if (command == "info")
{
    PrintConnectionInfo(config, Console.Out);
    return 0;
}

var builder = WebApplication.CreateSlimBuilder(rest.ToArray());
builder.Host.UseSystemd();
builder.Host.UseWindowsService(o => o.ServiceName = "ProtoSim");
builder.Services.AddSingleton(config);
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = RemoteJson.Options.PropertyNamingPolicy;
    foreach (var c in RemoteJson.Options.Converters) o.SerializerOptions.Converters.Add(c);
});
builder.WebHost.ConfigureKestrel(k =>
{
    k.Limits.MaxRequestBodySize = 256L * 1024 * 1024; // big projects
    void Configure(Microsoft.AspNetCore.Server.Kestrel.Core.ListenOptions listen)
    {
        if (!config.DisableHttps) listen.UseHttps(config.LoadCertificate());
    }
    // ListenAnyIP uses IPv6 dual-mode where available and falls back to IPv4 on hosts without IPv6.
    if (config.Listen is "*" or "") k.ListenAnyIP(config.Port, Configure);
    else k.Listen(IPAddress.Parse(config.Listen), config.Port, Configure);
});

var catalog = BuiltInPlugins.CreateCatalog(config.PluginsPath, out var pluginErrors);
await using var runtime = new SimulatorRuntime(catalog, config.ProjectPath, config.Home) { SimulationEnabled = config.SimulationEnabled };

var app = builder.Build();
var log = app.Logger;
foreach (var e in pluginErrors) log.LogWarning("Plugin: {Error}", e);
try
{
    await runtime.OpenAsync();
    log.LogInformation(File.Exists(config.ProjectPath) ? "Opened {Project}" : "No project yet at {Project}; open one in the desktop app while connected", config.ProjectPath);
}
catch (Exception ex)
{
    log.LogError(ex, "Couldn't open {Project}; starting with an empty project", config.ProjectPath);
}
foreach (var w in runtime.Warnings) log.LogWarning("{Warning}", w);

app.UseMiddleware<TokenAuth>();
app.MapGet("/", () => Results.Text("ProtoSim server. Connect with the ProtoSim desktop app (File > Connect to server).\n"));
Api.Map(app, runtime, config);

var writer = new StringWriter();
PrintConnectionInfo(config, writer, showToken: false);
log.LogInformation("{Info}", writer.ToString().TrimEnd());
await app.RunAsync();
return 0;

static void PrintConnectionInfo(ServerConfig config, TextWriter output, bool showToken = true)
{
    var scheme = config.DisableHttps ? "http" : "https";
    output.WriteLine($"ProtoSim server {Api.Version}");
    output.WriteLine($"  Home folder:  {config.Home}");
    output.WriteLine($"  Project:      {config.ProjectPath}");
    output.WriteLine($"  Address:      {scheme}://{Environment.MachineName.ToLowerInvariant()}:{config.Port}");
    foreach (var ip in ServerConfig.LocalAddresses())
        output.WriteLine($"                {scheme}://{(ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{ip}]" : ip.ToString())}:{config.Port}");
    if (!config.DisableHttps)
    {
        using var cert = config.LoadCertificate();
        output.WriteLine($"  Certificate:  SHA-256 {ServerConfig.Fingerprint(cert)}");
    }
    else output.WriteLine("  HTTPS is off: the token and traffic are not encrypted.");
    output.WriteLine(showToken ? $"  Access token: {config.Token}" : "  Access token: run 'protosim-server info' to show it");
}
