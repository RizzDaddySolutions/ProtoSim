using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;

namespace ProtoSim.Server;

/// <summary>
/// Serves the browser client (embedded in the executable, so a single-file publish carries it) and adds security
/// headers to every response. The page itself needs no token; every /api call it makes does.
/// </summary>
internal static class WebUi
{
    internal const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; connect-src 'self'; " +
        "frame-ancestors 'none'; base-uri 'none'; form-action 'none'; object-src 'none'";

    private static readonly Assembly Assembly = typeof(WebUi).Assembly;
    private static readonly ConcurrentDictionary<string, (byte[] Bytes, string ETag)?> Cache = new(StringComparer.Ordinal);

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".ico"] = "image/x-icon",
        [".png"] = "image/png",
        [".woff2"] = "font/woff2",
    };

    public static void UseSecurityHeaders(WebApplication app) => app.Use(async (context, next) =>
    {
        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Cross-Origin-Opener-Policy"] = "same-origin";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        if (context.Request.Path.StartsWithSegments("/api")) headers.CacheControl = "no-store";
        else headers.ContentSecurityPolicy = ContentSecurityPolicy;
        await next(context);
    });

    public static void Map(WebApplication app)
    {
        app.MapGet("/", (HttpContext context) => Serve(context, "index.html"));
        app.MapGet("/index.html", (HttpContext context) => Serve(context, "index.html"));
        app.MapGet("/app/{file}", (HttpContext context, string file) => Serve(context, file));
    }

    internal static bool IsSafeName(string file) =>
        file.Length is > 0 and < 64 && file.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && !file.StartsWith('.') && !file.Contains("..");

    private static IResult Serve(HttpContext context, string file)
    {
        if (!IsSafeName(file) || !ContentTypes.TryGetValue(Path.GetExtension(file), out var type)) return Results.NotFound();
        var entry = Cache.GetOrAdd(file, Load);
        if (entry is not { } content) return Results.NotFound();
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers.ETag = content.ETag;
        if (context.Request.Headers.IfNoneMatch == content.ETag) return Results.StatusCode(StatusCodes.Status304NotModified);
        return Results.Bytes(content.Bytes, type);
    }

    private static (byte[], string)? Load(string file)
    {
        using var stream = Assembly.GetManifestResourceStream("web/" + file);
        if (stream == null) return null;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        return (bytes, "\"" + Convert.ToHexString(SHA256.HashData(bytes))[..16] + "\"");
    }
}
