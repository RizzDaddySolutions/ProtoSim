using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace ProtoSim.Server;

/// <summary>
/// The server's settings, kept in server.json in its home folder. Created on first run with a random access token
/// and a self-signed HTTPS certificate; the desktop app pins that certificate's fingerprint.
/// </summary>
public sealed class ServerConfig
{
    public const int DefaultPort = 5880;

    /// <summary>TCP port of the configuration API.</summary>
    public int Port { get; set; } = DefaultPort;

    /// <summary>Address to listen on: "*" for every interface, or e.g. "127.0.0.1".</summary>
    public string Listen { get; set; } = "*";

    /// <summary>Clients send this as "Authorization: Bearer &lt;token&gt;".</summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>The project the server runs; relative paths are under the home folder.</summary>
    public string Project { get; set; } = "project.psim";

    /// <summary>PFX file with the HTTPS certificate; relative paths are under the home folder.</summary>
    public string Certificate { get; set; } = "server.pfx";

    /// <summary>Serve plain HTTP instead of HTTPS (only behind a TLS proxy or on an isolated network).</summary>
    public bool DisableHttps { get; set; }

    /// <summary>Whether simulated values run; changed from the desktop app and kept between runs.</summary>
    public bool SimulationEnabled { get; set; } = true;

    /// <summary>Folder with extra protocol plugins (*.dll); relative paths are under the home folder.</summary>
    public string Plugins { get; set; } = "Plugins";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string Home { get; private set; } = string.Empty;
    public string FilePath => Path.Combine(Home, "server.json");
    public string ProjectPath => Path.GetFullPath(Path.Combine(Home, Project));
    public string CertificatePath => Path.GetFullPath(Path.Combine(Home, Certificate));
    public string PluginsPath => Path.GetFullPath(Path.Combine(Home, Plugins));

    /// <summary>
    /// The home folder: --home, else PROTOSIM_HOME (the systemd unit sets /var/lib/protosim), else a per-user folder.
    /// </summary>
    public static string ResolveHome(string? argument)
    {
        if (!string.IsNullOrWhiteSpace(argument)) return Path.GetFullPath(argument);
        var env = Environment.GetEnvironmentVariable("PROTOSIM_HOME");
        if (!string.IsNullOrWhiteSpace(env)) return Path.GetFullPath(env);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "ProtoSim", "server");
    }

    /// <summary>Loads server.json from <paramref name="home"/>, creating it (and a token and certificate) when missing.</summary>
    public static ServerConfig LoadOrCreate(string home)
    {
        Directory.CreateDirectory(home);
        var file = Path.Combine(home, "server.json");
        ServerConfig config;
        bool changed = false;
        if (File.Exists(file))
        {
            config = JsonSerializer.Deserialize<ServerConfig>(File.ReadAllText(file), JsonOptions) ?? new ServerConfig();
        }
        else
        {
            config = new ServerConfig();
            changed = true;
        }
        config.Home = home;
        if (string.IsNullOrWhiteSpace(config.Token))
        {
            config.Token = NewToken();
            changed = true;
        }
        if (changed) config.Save();
        if (!config.DisableHttps && !File.Exists(config.CertificatePath)) CreateCertificate(config.CertificatePath);
        return config;
    }

    public void Save()
    {
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions));
        RestrictToOwner(temp);
        File.Move(temp, FilePath, overwrite: true);
    }

    public static string NewToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Only the service account may read the token and private key.</summary>
    private static void RestrictToOwner(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
        catch (Exception) { }
    }

    public X509Certificate2 LoadCertificate() => X509CertificateLoader.LoadPkcs12FromFile(CertificatePath, null);

    /// <summary>SHA-256 of the certificate, as the desktop app shows and pins it (AB:CD:...).</summary>
    public static string Fingerprint(X509Certificate2 certificate) =>
        string.Join(':', Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256)).Chunk(2).Select(c => new string(c)));

    /// <summary>A self-signed certificate for this computer's name and addresses, valid for 10 years.</summary>
    public static void CreateCertificate(string path)
    {
        var host = Dns.GetHostName();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={host}, O=ProtoSim", key, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(host);
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        foreach (var ip in LocalAddresses()) san.AddIpAddress(ip);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx));
        RestrictToOwner(path);
    }

    public static IEnumerable<IPAddress> LocalAddresses()
    {
        IEnumerable<IPAddress> list;
        try
        {
            list = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(a => a.Address))
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork || (a.AddressFamily == AddressFamily.InterNetworkV6 && !a.IsIPv6LinkLocal))
                .ToList();
        }
        catch (Exception) { list = []; }
        return list;
    }
}
