using ProtoSim.Core.Logic;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;

namespace ProtoSim.Runtime;

/// <summary>Every project tag as "Device/Tag", "Device/Address" and (when unique) "Tag", for logic and network links.</summary>
public sealed class RuntimeTagDirectory : ITagDirectory
{
    private volatile Dictionary<string, SimTag> _map = new(StringComparer.OrdinalIgnoreCase);
    private readonly ClientLogicTags _clients = new();

    public SimTag? Find(string reference) => _clients.Find(reference.Trim()) ?? _map.GetValueOrDefault(reference.Trim());

    public IReadOnlyList<string> References { get; private set; } = [];

    public void Refresh(IEnumerable<RuntimeDevice> devices, IEnumerable<ClientSession>? clients = null)
    {
        var map = new Dictionary<string, SimTag>(StringComparer.OrdinalIgnoreCase);
        var refs = new List<string>();
        foreach (var d in devices)
        {
            var tags = d.Tags;
            foreach (var t in tags)
                if (map.TryAdd($"{d.Name}/{t.Name}", t)) refs.Add($"{d.Name}/{t.Name}");
            foreach (var t in tags) map.TryAdd($"{d.Name}/{t.Address}", t);
        }
        TagNames.AddUnique(map, devices.SelectMany(d => d.Tags));
        _clients.Refresh(clients ?? []);
        _map = map;
        References = [.. refs, .. _clients.References];
    }
}
