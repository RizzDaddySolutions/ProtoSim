using System.Diagnostics;
using System.Text.Json;

namespace ProtoSim.Remote.Contracts;

/// <summary>A ProtoSim server this computer has connected to. The token itself is kept in the macOS Keychain where available.</summary>
public sealed class SavedConnection
{
    public string Address { get; set; } = string.Empty;
    public string? Fingerprint { get; set; }

    /// <summary>Only used where there is no Keychain (Windows/Linux builds), in a file only this user can read.</summary>
    public string? Token { get; set; }

    public DateTime LastUsedUtc { get; set; }
}

/// <summary>Remembers ProtoSim servers (address, trusted certificate, token) between runs.</summary>
public sealed class ConnectionStore
{
    private const string KeychainService = "ProtoSim server";
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly string _file;

    public ConnectionStore(string? directory = null)
    {
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "ProtoSim");
        _file = Path.Combine(directory, "servers.json");
        Connections = Load();
    }

    public List<SavedConnection> Connections { get; }

    public SavedConnection? Find(string address) => Connections.FirstOrDefault(c => string.Equals(c.Address, address, StringComparison.OrdinalIgnoreCase));

    public SavedConnection? MostRecent => Connections.OrderByDescending(c => c.LastUsedUtc).FirstOrDefault();

    private List<SavedConnection> Load()
    {
        try { return File.Exists(_file) ? JsonSerializer.Deserialize<List<SavedConnection>>(File.ReadAllText(_file), Options) ?? [] : []; }
        catch (Exception) { return []; }
    }

    public void Remember(string address, string token, string? fingerprint)
    {
        var c = Find(address);
        if (c == null) Connections.Add(c = new SavedConnection { Address = address });
        c.Fingerprint = fingerprint;
        c.LastUsedUtc = DateTime.UtcNow;
        c.Token = UseKeychain && KeychainSet(address, token) ? null : token;
        Save();
    }

    /// <summary>Forgets a server: its address, trusted certificate and token.</summary>
    public void Forget(string address)
    {
        if (Find(address) is not { } c) return;
        Connections.Remove(c);
        if (UseKeychain) KeychainDelete(c.Address);
        Save();
    }

    /// <summary>Saved servers, most recently used first.</summary>
    public IReadOnlyList<SavedConnection> ByRecent => Connections.OrderByDescending(c => c.LastUsedUtc).ToList();

    public string? TokenFor(SavedConnection c) => c.Token ?? (UseKeychain ? KeychainGet(c.Address) : null);

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, JsonSerializer.Serialize(Connections, Options));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception) { }
    }

    private static bool UseKeychain => OperatingSystem.IsMacOS();

    private static bool KeychainSet(string account, string token) =>
        Run("security", ["add-generic-password", "-U", "-s", KeychainService, "-a", account, "-w", token], out _) == 0;

    private static void KeychainDelete(string account) =>
        Run("security", ["delete-generic-password", "-s", KeychainService, "-a", account], out _);

    private static string? KeychainGet(string account) =>
        Run("security", ["find-generic-password", "-s", KeychainService, "-a", account, "-w"], out var output) == 0 ? output.Trim() : null;

    private static int Run(string file, string[] args, out string output)
    {
        output = string.Empty;
        try
        {
            var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(10_000);
            return p.ExitCode;
        }
        catch (Exception) { return -1; }
    }
}
