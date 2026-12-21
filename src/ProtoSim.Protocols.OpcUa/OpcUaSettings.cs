using System.ComponentModel.DataAnnotations;

namespace ProtoSim.Protocols.OpcUa;

public sealed class OpcUaServerSettings
{
    [Display(Name = "Host Name", GroupName = "Endpoint", Order = 1, Description = "Host name used in the endpoint URL. The server listens on all interfaces; use this machine's name if clients connect from other computers.")]
    public string HostName { get; set; } = "localhost";

    [Display(Name = "TCP Port", GroupName = "Endpoint", Order = 2, Description = "Standard OPC UA port is 4840.")]
    [Range(1, 65535)]
    public int Port { get; set; } = 4840;

    [Display(Name = "Endpoint Path", GroupName = "Endpoint", Order = 3, Description = "Optional path after the port, e.g. /ProtoSim. Leave empty for opc.tcp://host:port.")]
    public string EndpointPath { get; set; } = string.Empty;

    [Display(Name = "Application Name", GroupName = "Application", Order = 10, Description = "Also used for the certificate subject and the application URI.")]
    public string ApplicationName { get; set; } = "ProtoSim OPC UA Server";

    [Display(Name = "Namespace URI", GroupName = "Application", Order = 11, Description = "Namespace of the simulated variables (normally namespace index 2).")]
    public string NamespaceUri { get; set; } = "http://www.protosim.com/DA/";

    [Display(Name = "Root Folder", GroupName = "Application", Order = 12,
        Description = "Optional folder under Objects that holds all simulated variables. Empty = the tag folders (BOB in BOB.MARY.SUE.PV) sit directly under Objects.")]
    public string RootFolder { get; set; } = string.Empty;

    [Display(Name = "Tag Name Prefix", GroupName = "Application", Order = 13,
        Description = "Optional text put in front of each tag address in its NodeId. With AREA1! the tag PUMP01.Speed gets NodeId ns=2;s=AREA1!PUMP01.Speed, which AVEVA GATEWAY addresses as /DA/s=AREA1!PUMP01.Speed. Folders are not changed. Addresses entered as ns=…;s=… or /DA/s=0:… are used as typed.")]
    public string TagPrefix { get; set; } = string.Empty;

    /// <summary>The trimmed tag name prefix; throws when it contains a character not allowed in a NodeId.</summary>
    internal string ValidTagPrefix()
    {
        var prefix = (TagPrefix ?? string.Empty).Trim();
        if (prefix.Any(c => char.IsControl(c) || c is ';' or '<' or '>' or '&'))
            throw new FormatException($"The tag name prefix '{prefix}' contains a character that is not allowed (; < > & or control characters).");
        return prefix;
    }

    [Display(Name = "Allow Unsecured (None)", GroupName = "Security", Order = 20, Description = "Offer an endpoint without signing or encryption. Easiest for testing.")]
    public bool AllowSecurityNone { get; set; } = true;

    [Display(Name = "Basic256Sha256 Sign", GroupName = "Security", Order = 21)]
    public bool AllowSign { get; set; } = true;

    [Display(Name = "Basic256Sha256 Sign & Encrypt", GroupName = "Security", Order = 22)]
    public bool AllowSignAndEncrypt { get; set; } = true;

    [Display(Name = "Auto-Accept Client Certificates", GroupName = "Security", Order = 23, Description = "Trust any client certificate. Turn off to require certificates in the trusted store (pki folder).")]
    public bool AutoAcceptUntrustedCertificates { get; set; } = true;

    [Display(Name = "Allow Anonymous", GroupName = "Users", Order = 30)]
    public bool AllowAnonymous { get; set; } = true;

    [Display(Name = "User Name", GroupName = "Users", Order = 31, Description = "If set, clients may log in with this user name and password.")]
    public string UserName { get; set; } = string.Empty;

    [Display(Name = "Password", GroupName = "Users", Order = 32)]
    public string Password { get; set; } = string.Empty;

    [Display(Name = "Allow Writes", GroupName = "Behavior", Order = 40, Description = "When off, variables are read-only for clients.")]
    public bool AllowWrites { get; set; } = true;

    [Display(Name = "Max Sessions", GroupName = "Behavior", Order = 41)]
    [Range(1, 1000)]
    public int MaxSessions { get; set; } = 50;

    [Display(Name = "Min Sampling Interval (ms)", GroupName = "Behavior", Order = 42, Description = "Fastest sampling the server allows for monitored items.")]
    [Range(10, 60_000)]
    public int MinSamplingIntervalMs { get; set; } = 100;
}
