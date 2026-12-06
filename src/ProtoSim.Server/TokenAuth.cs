using System.Security.Cryptography;
using System.Text;
using ProtoSim.Remote.Contracts;

namespace ProtoSim.Server;

/// <summary>Requires "Authorization: Bearer &lt;token&gt;" on every /api call. Repeated failures from one address are slowed down.</summary>
internal sealed class TokenAuth(RequestDelegate next, ServerConfig config, ILogger<TokenAuth> log)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api"))
        {
            await next(context);
            return;
        }
        var header = context.Request.Headers.Authorization.ToString();
        const string prefix = "Bearer ";
        bool ok = header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && Matches(header[prefix.Length..].Trim(), config.Token);
        if (ok)
        {
            await next(context);
            return;
        }
        log.LogWarning("Rejected {Method} {Path} from {Remote}: missing or wrong token", context.Request.Method, context.Request.Path, context.Connection.RemoteIpAddress);
        await Task.Delay(500); // makes guessing the token slow
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.Headers.WWWAuthenticate = "Bearer";
        await context.Response.WriteAsJsonAsync(new ProblemDto { Error = "Missing or wrong access token." }, RemoteJson.Options);
    }

    internal static bool Matches(string given, string expected) =>
        expected.Length > 0 && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(given)), SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
}
