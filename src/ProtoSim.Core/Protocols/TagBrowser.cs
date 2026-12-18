using ProtoSim.Core.Data;

namespace ProtoSim.Core.Protocols;

/// <summary>A variable discovered on an endpoint, independent of any project device or tag.</summary>
/// <param name="Name">Display name supplied by the server.</param>
/// <param name="Path">Display path in the server's browse hierarchy.</param>
/// <param name="Address">Protocol-specific address used to read or write the variable.</param>
/// <param name="DataType">Supported scalar type, or null when the type is unsupported or unavailable.</param>
/// <param name="CanRead">Whether the current user may read the value; null when unknown.</param>
/// <param name="CanWrite">Whether the current user may write the value; null when unknown.</param>
/// <param name="Problem">Metadata that could not be obtained or is not supported.</param>
public sealed record BrowsedTag(string Name, string Path, string Address, TagDataType? DataType,
    bool? CanRead, bool? CanWrite, string? Problem);

/// <summary>Optional capability for protocol clients whose endpoints expose a browseable namespace.</summary>
public interface IProtocolTagBrowser
{
    /// <summary>Browses an endpoint. Connection and protocol failures are reported by exceptions.</summary>
    Task<IReadOnlyList<BrowsedTag>> BrowseTagsAsync(CancellationToken cancellationToken = default);
}
