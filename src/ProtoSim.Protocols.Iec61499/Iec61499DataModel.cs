using System.Collections.Concurrent;
using ProtoSim.Core.Data;

namespace ProtoSim.Protocols.Iec61499;

/// <summary>Pins of a simulated IEC 61499 device: each tag is one Resource.FB.Pin.</summary>
public sealed class Iec61499DataModel : IDeviceDataModel
{
    public IReadOnlyList<IDataArea> Areas { get; } = [];

    /// <summary>Values by Resource.FB.Pin (case-insensitive, like IEC 61131-3 identifiers).</summary>
    internal NamedTagStore Store { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Pins with a watch, which READ Watches reports. Shared by all connections, as in a real runtime.</summary>
    internal ConcurrentDictionary<string, byte> Watches { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Pins a client has forced.</summary>
    internal ConcurrentDictionary<string, byte> Forced { get; } = new(StringComparer.OrdinalIgnoreCase);

    public ITagBinding Bind(string address, TagDataType type, WordOrder order) =>
        Store.Bind(Iec61499Address.Parse(address).Key, type);

    internal IReadOnlyList<string> Resources() =>
        Store.All().Select(t => Iec61499Address.Parse(t.Name).Resource).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    internal bool HasResource(string resource) =>
        Store.All().Any(t => Iec61499Address.Parse(t.Name).Resource.Equals(resource, StringComparison.OrdinalIgnoreCase));

    internal IReadOnlyList<string> FbsOf(string resource) =>
        Store.All().Select(t => Iec61499Address.Parse(t.Name))
            .Where(a => a.Resource.Equals(resource, StringComparison.OrdinalIgnoreCase))
            .Select(a => a.Fb).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
