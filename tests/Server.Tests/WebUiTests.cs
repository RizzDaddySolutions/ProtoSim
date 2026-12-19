using System.Text.RegularExpressions;
using ProtoSim.Server;

namespace ProtoSim.Server.Tests;

/// <summary>The browser client is embedded in the server; a file it loads but that isn't embedded leaves the page blank.</summary>
public class WebUiTests
{
    private static readonly System.Reflection.Assembly Server = typeof(WebUi).Assembly;

    private static string Read(string name)
    {
        using var stream = Server.GetManifestResourceStream("web/" + name) ?? throw new FileNotFoundException(name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public void Every_file_the_page_loads_is_embedded()
    {
        var embedded = Server.GetManifestResourceNames().Where(n => n.StartsWith("web/", StringComparison.Ordinal)).Select(n => n[4..]).ToHashSet();
        Assert.Contains("index.html", embedded);
        Assert.Contains("app.js", embedded);

        var missing = new List<string>();
        foreach (Match m in Regex.Matches(Read("index.html"), "(?:src|href)=\"/app/([^\"]+)\""))
            if (!embedded.Contains(m.Groups[1].Value)) missing.Add($"index.html -> {m.Groups[1].Value}");
        foreach (var js in embedded.Where(n => n.EndsWith(".js", StringComparison.Ordinal)))
        {
            foreach (Match m in Regex.Matches(Read(js), @"(?:from|import)\s+'\./([^']+)'"))
            {
                if (!embedded.Contains(m.Groups[1].Value)) missing.Add($"{js} -> {m.Groups[1].Value}");
                Assert.True(WebUi.IsSafeName(m.Groups[1].Value), $"{m.Groups[1].Value} can't be served under /app/");
            }
        }
        Assert.Empty(missing);
    }
}
