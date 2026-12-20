using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace ProtoSim.Remote.Contracts;

/// <summary>The server's certificate isn't the one the user trusted (or none was trusted yet).</summary>
public sealed class UntrustedCertificateException(string fingerprint, bool changed)
    : Exception(changed
        ? $"The server's certificate has changed (now SHA-256 {fingerprint}). If you didn't regenerate it, someone may be intercepting the connection."
        : $"First connection: check that the certificate fingerprint matches the one 'protosim-server info' prints on the server.")
{
    public string Fingerprint { get; } = fingerprint;
    public bool Changed { get; } = changed;
}

/// <summary>An API error the server explained (400/404) or a refused token (401).</summary>
public sealed class RemoteApiException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>
/// Talks to protosim-server. HTTPS certificates are trusted by SHA-256 fingerprint ("pinning"), because the server
/// makes its own self-signed certificate; the fingerprint is confirmed by the user on the first connection.
/// </summary>
public sealed class RemoteClient : IDisposable
{
    private readonly HttpClient _http;
    private string? _presented;

    public RemoteClient(Uri baseAddress, string token, string? pinnedFingerprint, TimeSpan? timeout = null)
    {
        BaseAddress = baseAddress;
        PinnedFingerprint = pinnedFingerprint;
        var handler = new SocketsHttpHandler
        {
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = Validate },
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        _http = new HttpClient(handler) { BaseAddress = baseAddress, Timeout = timeout ?? TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    public Uri BaseAddress { get; }
    public string? PinnedFingerprint { get; }

    public static string Fingerprint(X509Certificate certificate) =>
        string.Join(':', Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData())).Chunk(2).Select(c => new string(c)));

    public static bool SameFingerprint(string? a, string? b) =>
        a != null && b != null && string.Equals(a.Replace(":", "").Replace(" ", ""), b.Replace(":", "").Replace(" ", ""), StringComparison.OrdinalIgnoreCase);

    private bool Validate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate == null) return false;
        _presented = Fingerprint(certificate);
        return SameFingerprint(_presented, PinnedFingerprint);
    }

    /// <summary>"host" or "host:port" or a full URL → the server's base URL (HTTPS and port 5880 unless given).</summary>
    public static Uri ParseAddress(string text)
    {
        text = text.Trim();
        if (text.Length == 0) throw new FormatException("Enter the server's name or address, e.g. scada-simulator.attlocal.net.");
        if (!text.Contains("://")) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            throw new FormatException($"'{text}' isn't a valid server address.");
        var builder = new UriBuilder(uri) { Path = "/" };
        if (uri.IsDefaultPort && !text.Contains($"{uri.Host}:{uri.Port}", StringComparison.OrdinalIgnoreCase)) builder.Port = 5880;
        return builder.Uri;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, ct);
        }
        catch (HttpRequestException ex) when (_presented != null && !SameFingerprint(_presented, PinnedFingerprint))
        {
            throw new UntrustedCertificateException(_presented, PinnedFingerprint != null) { Source = ex.Source };
        }
        if (response.IsSuccessStatusCode) return response;

        string message;
        try { message = (await response.Content.ReadFromJsonAsync<ProblemDto>(RemoteJson.Options, ct))?.Error ?? response.ReasonPhrase ?? "Request failed"; }
        catch (Exception) { message = $"{(int)response.StatusCode} {response.ReasonPhrase}"; }
        if (response.StatusCode == HttpStatusCode.Unauthorized) message = "The server refused the access token. Run 'protosim-server info' on the server to see the right one.";
        response.Dispose();
        throw new RemoteApiException(response.StatusCode, message);
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken ct = default)
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, path), ct);
        return (await response.Content.ReadFromJsonAsync<T>(RemoteJson.Options, ct))!;
    }

    private async Task<T?> SendJsonAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(method, path);
        if (body != null) request.Content = JsonContent.Create(body, body.GetType(), options: RemoteJson.Options);
        using var response = await SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NoContent || typeof(T) == typeof(object)) return default;
        return await response.Content.ReadFromJsonAsync<T>(RemoteJson.Options, ct);
    }

    private Task SendAsync(HttpMethod method, string path, object? body = null) => SendJsonAsync<object>(method, path, body);

    private static string E(string segment) => Uri.EscapeDataString(segment);

    // ---- API ----

    public Task<ServerInfoDto> GetInfoAsync(CancellationToken ct = default) => GetAsync<ServerInfoDto>("api/info", ct);
    public Task<List<PluginDto>> GetPluginsAsync() => GetAsync<List<PluginDto>>("api/plugins");
    public Task SetSimulationAsync(bool enabled) => SendAsync(HttpMethod.Put, "api/simulation", new SimulationSwitchDto { Enabled = enabled });

    public async Task<byte[]> DownloadProjectAsync()
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, "api/project"), default);
        return await response.Content.ReadAsByteArrayAsync();
    }

    public async Task UploadProjectAsync(byte[] project)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "api/project") { Content = new ByteArrayContent(project) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        (await SendAsync(request, default)).Dispose();
    }

    /// <summary>Sends the whole project; the server applies only what changed (see SimulatorRuntime.ApplyAsync).</summary>
    /// <returns>The server's configuration revision after the change.</returns>
    public async Task<long> ApplyProjectAsync(byte[] project)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "api/project/apply") { Content = new ByteArrayContent(project) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var response = await SendAsync(request, default);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        return doc.RootElement.TryGetProperty("revision", out var r) ? r.GetInt64() : 0;
    }

    public Task<RuntimeStateDto> GetStateAsync(string? device, long after, CancellationToken ct = default) =>
        GetAsync<RuntimeStateDto>($"api/state?device={E(device ?? "")}&after={after}", ct);

    public Task DropConnectionAsync(string device, long id) => SendAsync(HttpMethod.Post, $"api/devices/{E(device)}/connections/{id}/drop");
    public Task ResetStatisticsAsync(string device) => SendAsync(HttpMethod.Post, $"api/devices/{E(device)}/statistics/reset");

    /// <summary>Program tab of an emulated PLC: action is run, stop or coldstart.</summary>
    public Task PlcCommandAsync(string device, string action) => SendAsync(HttpMethod.Post, $"api/devices/{E(device)}/program/{action}");
    public Task<AreaValuesDto> GetAreaAsync(string device, string area, int start, int count, CancellationToken ct = default) =>
        GetAsync<AreaValuesDto>($"api/devices/{E(device)}/areas/{E(area)}?start={start}&count={count}", ct);
    public Task WriteAreaAsync(string device, string area, int start, ushort[] values) =>
        SendAsync(HttpMethod.Put, $"api/devices/{E(device)}/areas/{E(area)}", new AreaValuesDto { Start = start, Values = values });
    public Task SaveProjectAsync() => SendAsync(HttpMethod.Post, "api/project/save");

    public Task<List<DeviceDto>> GetDevicesAsync(CancellationToken ct = default) => GetAsync<List<DeviceDto>>("api/devices", ct);
    public Task<DeviceDetailDto> GetDeviceAsync(string name) => GetAsync<DeviceDetailDto>($"api/devices/{E(name)}");
    public async Task<DeviceDetailDto> AddDeviceAsync(NewDeviceDto device) => (await SendJsonAsync<DeviceDetailDto>(HttpMethod.Post, "api/devices", device))!;
    public async Task<DeviceDetailDto> UpdateDeviceAsync(string name, DeviceUpdateDto update) => (await SendJsonAsync<DeviceDetailDto>(HttpMethod.Patch, $"api/devices/{E(name)}", update))!;
    public Task RemoveDeviceAsync(string name) => SendAsync(HttpMethod.Delete, $"api/devices/{E(name)}");
    public Task StartDeviceAsync(string name) => SendAsync(HttpMethod.Post, $"api/devices/{E(name)}/start");
    public Task StopDeviceAsync(string name) => SendAsync(HttpMethod.Post, $"api/devices/{E(name)}/stop");
    public Task StartAllAsync() => SendAsync(HttpMethod.Post, "api/devices/start-all");
    public Task StopAllAsync() => SendAsync(HttpMethod.Post, "api/devices/stop-all");
    public Task RunScenarioAsync(string name, double speed) => SendAsync(HttpMethod.Post, $"api/devices/{E(name)}/scenario/run?speed={speed.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
    public async Task<ReplayStartedDto> StartReplayAsync(string device, ReplayRequestDto request) =>
        (await SendJsonAsync<ReplayStartedDto>(HttpMethod.Post, $"api/devices/{E(device)}/replay", request))!;
    public Task StopReplayAsync(string device) => SendAsync(HttpMethod.Post, $"api/devices/{E(device)}/replay/stop");
    public Task StopScenarioAsync(string name) => SendAsync(HttpMethod.Post, $"api/devices/{E(name)}/scenario/stop");
    public Task<List<LogEntryDto>> GetLogAsync(string name, long after, CancellationToken ct = default) => GetAsync<List<LogEntryDto>>($"api/devices/{E(name)}/log?after={after}", ct);

    public Task<List<TagDto>> GetTagsAsync(string device, CancellationToken ct = default) => GetAsync<List<TagDto>>($"api/devices/{E(device)}/tags", ct);
    public async Task<TagDto> AddTagAsync(string device, TagDto tag) => (await SendJsonAsync<TagDto>(HttpMethod.Post, $"api/devices/{E(device)}/tags", tag))!;
    public async Task<TagDto> UpdateTagAsync(string device, string tag, TagDto update) => (await SendJsonAsync<TagDto>(HttpMethod.Put, $"api/devices/{E(device)}/tags/{E(tag)}", update))!;
    public Task RemoveTagAsync(string device, string tag) => SendAsync(HttpMethod.Delete, $"api/devices/{E(device)}/tags/{E(tag)}");
    public async Task<TagDto> WriteValueAsync(string device, string tag, string value) =>
        (await SendJsonAsync<TagDto>(HttpMethod.Put, $"api/devices/{E(device)}/tags/{E(tag)}/value", new TagValueDto { Value = value }))!;

    public Task StartClientAsync(string id) => SendAsync(HttpMethod.Post, $"api/clients/{E(id)}/start");
    public Task StopClientAsync(string id) => SendAsync(HttpMethod.Post, $"api/clients/{E(id)}/stop");
    public Task ReadClientAsync(string id) => SendAsync(HttpMethod.Post, $"api/clients/{E(id)}/read");
    public Task<List<ClientBrowseTagDto>> BrowseClientAsync(string id) => GetAsync<List<ClientBrowseTagDto>>($"api/clients/{E(id)}/browse");
    public Task WriteClientTagAsync(string clientId, string tagId, string value) =>
        SendAsync(HttpMethod.Put, $"api/clients/{E(clientId)}/tags/{E(tagId)}/value", new TagValueDto { Value = value });
    public Task<List<LinkDto>> GetLinksAsync(CancellationToken ct = default) => GetAsync<List<LinkDto>>("api/links", ct);
    public Task StartLinkAsync(string name) => SendAsync(HttpMethod.Post, $"api/links/{E(name)}/start");
    public Task StopLinkAsync(string name) => SendAsync(HttpMethod.Post, $"api/links/{E(name)}/stop");
    public Task RunLogicAsync() => SendAsync(HttpMethod.Post, "api/logic/run");
    public Task StopLogicAsync() => SendAsync(HttpMethod.Post, "api/logic/stop");

    public void Dispose() => _http.Dispose();
}
