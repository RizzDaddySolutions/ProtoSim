using ProtoSim.Remote.Contracts;

namespace ProtoSim.Server.Tests;

public sealed class SecurityTests
{
    [Fact]
    public void Token_must_match_exactly()
    {
        Assert.True(TokenAuth.Matches("abc", "abc"));
        Assert.False(TokenAuth.Matches("abd", "abc"));
        Assert.False(TokenAuth.Matches("", ""));
        Assert.False(TokenAuth.Matches("abc", ""));
    }

    [Fact]
    public void New_server_gets_a_token_and_a_certificate_the_client_fingerprints_the_same_way()
    {
        var home = Path.Combine(Path.GetTempPath(), "protosim-server-" + Guid.NewGuid().ToString("N"));
        try
        {
            var config = ServerConfig.LoadOrCreate(home);
            Assert.True(config.Token.Length >= 40);
            Assert.True(File.Exists(config.CertificatePath));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(config.FilePath));

            using var cert = config.LoadCertificate();
            Assert.True(RemoteClient.SameFingerprint(ServerConfig.Fingerprint(cert), RemoteClient.Fingerprint(cert)));

            // Reloading keeps the same token.
            Assert.Equal(config.Token, ServerConfig.LoadOrCreate(home).Token);
        }
        finally { Directory.Delete(home, true); }
    }

    [Theory]
    [InlineData("scada-simulator.attlocal.net", "https://scada-simulator.attlocal.net:5880/")]
    [InlineData("scada-simulator.attlocal.net:6000", "https://scada-simulator.attlocal.net:6000/")]
    [InlineData("http://10.0.0.5", "http://10.0.0.5:5880/")]
    [InlineData("https://scada-simulator.attlocal.net:443", "https://scada-simulator.attlocal.net/")]
    public void Server_addresses_default_to_https_on_port_5880(string text, string expected)
    {
        Assert.Equal(expected, RemoteClient.ParseAddress(text).ToString());
    }

    [Fact]
    public void Fingerprints_compare_without_separators_or_case()
    {
        Assert.True(RemoteClient.SameFingerprint("AB:CD:01", "abcd01"));
        Assert.False(RemoteClient.SameFingerprint("AB:CD:01", "AB:CD:02"));
        Assert.False(RemoteClient.SameFingerprint("AB", null));
    }
}
