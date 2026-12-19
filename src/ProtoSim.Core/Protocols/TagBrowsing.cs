using ProtoSim.Core.Data;

namespace ProtoSim.Core.Protocols;

/// <summary>A remotely discovered scalar tag. Writable is false when writing is not confirmed.</summary>
public sealed record BrowsedTag(string Name, string Address, TagDataType DataType, bool Writable);

/// <summary>Discovers tags available through a protocol client.</summary>
public interface IProtocolTagBrowser
{
    Task<IReadOnlyList<BrowsedTag>> BrowseTagsAsync(CancellationToken cancellationToken = default);
}

/// <summary>Queries the remote user's current write permission for a tag.</summary>
public interface IProtocolTagAccess
{
    Task<bool> IsTagWritableAsync(LinkPoint point, CancellationToken cancellationToken = default);
}
