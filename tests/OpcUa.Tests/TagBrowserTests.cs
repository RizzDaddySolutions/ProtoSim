using ProtoSim.Core.Data;
using ProtoSim.Core.Protocols;

namespace ProtoSim.OpcUa.Tests;

public sealed class TagBrowserTests(ServerFixture fixture) : IClassFixture<ServerFixture>
{
    [Fact]
    public async Task BrowseReturnsEndpointVariablesWithTypeAndUserAccess()
    {
        using var writable = fixture.Model.Bind("RoutineBrowser/Enabled", TagDataType.Bool, WordOrder.ABCD);
        using var readOnly = fixture.Model.Bind("RoutineBrowser/Measurement", TagDataType.Float32, WordOrder.ABCD);
        readOnly.RemoteWritable = false;
        await using var client = fixture.NewClient();
        IProtocolTagBrowser browser = client;

        var tags = await browser.BrowseTagsAsync(TestContext.Current.CancellationToken);

        var input = Assert.Single(tags, t => t.Address == "ns=2;s=RoutineBrowser/Enabled");
        Assert.Equal("Enabled", input.Name);
        Assert.Equal("RoutineBrowser/Enabled", input.Path);
        Assert.Equal(TagDataType.Bool, input.DataType);
        Assert.True(input.CanRead);
        Assert.True(input.CanWrite);
        Assert.Null(input.Problem);

        var output = Assert.Single(tags, t => t.Address == "ns=2;s=RoutineBrowser/Measurement");
        Assert.Equal(TagDataType.Float32, output.DataType);
        Assert.True(output.CanRead);
        Assert.False(output.CanWrite);
        Assert.Null(output.Problem);
        Assert.DoesNotContain(tags, t => t.Path == "RoutineBrowser");
    }

    [Fact]
    public async Task BrowseHonorsCancellation()
    {
        await using var client = fixture.NewClient();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await client.BrowseTagsAsync(cancellation.Token));
    }
}
