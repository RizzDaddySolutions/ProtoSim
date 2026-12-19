using ProtoSim.Core.Data;
using ProtoSim.Core.Project;
using ProtoSim.Core.Simulation;

namespace ProtoSim.Core.Protocols;

/// <summary>Synchronizes endpoint memory with client tags without replacing protocol server bindings.</summary>
public sealed class ClientBindings
{
    private readonly Dictionary<SimTag, (string Source, string Value)> _synced = [];

    public void Synchronize(IEnumerable<SimTag> endpointTags, IReadOnlyList<ClientSession> clients)
    {
        var tags = endpointTags.ToArray();
        var keep = tags.ToHashSet();
        foreach (var old in _synced.Keys.Where(t => !keep.Contains(t)).ToArray()) _synced.Remove(old);
        foreach (var tag in tags)
        {
            if (!tag.IsClientBound) { _synced.Remove(tag); tag.SourceError = null; continue; }
            var client = clients.FirstOrDefault(c => c.Id == tag.ClientId);
            var source = client?.Tags.FirstOrDefault(t => t.Id == tag.ClientTagId);
            tag.SourceWritable = source?.CanWrite == true;
            if (source == null) { tag.SourceError = client == null ? "The bound client was removed or is unavailable." : "Select a client tag (the bound tag is missing)."; _synced.Remove(tag); continue; }
            if (source.HasError || source.Value == null) { tag.SourceError = source.Error ?? "No remote value yet."; _synced.Remove(tag); continue; }
            if (tag.Binding is not { } binding) { tag.SourceError = "The endpoint tag address is invalid."; continue; }
            try
            {
                string key = $"{client!.Id}/{source.Id}";
                string current = ValueConverter.Format(binding.Read());
                if (_synced.TryGetValue(tag, out var previous) && previous.Source == key && previous.Value != current && source.CanWrite)
                {
                    client.QueueWrite(source, binding.Read());
                    _synced[tag] = (key, current);
                }
                if (source.WritePending) { tag.SourceError = null; continue; }
                binding.Write(source.Value);
                _synced[tag] = (key, ValueConverter.Format(binding.Read()));
                tag.SourceError = null;
            }
            catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or InvalidOperationException or ArgumentException)
            {
                tag.SourceError = ex.Message;
            }
        }
    }
}

public static class ClientMigration
{
    /// <summary>Converts old network links into client tables and endpoint source references once.</summary>
    public static void Upgrade(ProjectDocument doc)
    {
        foreach (var link in doc.Links)
        {
            var client = new ClientDocument
            {
                Name = link.Name, PluginId = link.PluginId, Settings = link.Settings,
                AutoPoll = link.AutoStart, PollIntervalMs = link.PollIntervalMs,
            };
            foreach (var point in link.Points)
            {
                var remote = new ClientTagDocument
                {
                    Name = string.IsNullOrEmpty(point.SourceName) ? point.Source : point.SourceName,
                    Address = point.Source, DataType = point.DataType, WordOrder = point.WordOrder,
                    Writable = point.Direction == LinkDirection.ReadWrite,
                };
                client.Tags.Add(remote);
                foreach (var device in doc.Devices)
                {
                    var tag = device.Tags.FirstOrDefault(t => string.Equals($"{device.Name}/{t.Name}", point.Target, StringComparison.OrdinalIgnoreCase)
                        || string.Equals($"{device.Name}/{t.Address}", point.Target, StringComparison.OrdinalIgnoreCase));
                    if (tag == null || !string.IsNullOrEmpty(tag.ClientId)) continue;
                    tag.ClientId = client.Id;
                    tag.ClientTagId = remote.Id;
                }
            }
            doc.Clients.Add(client);
        }
        doc.Links.Clear();
        foreach (var client in doc.Clients)
        {
            foreach (var mapping in client.Mappings)
            {
                var remote = client.Tags.FirstOrDefault(t => t.Address == mapping.Source);
                if (remote == null)
                {
                    remote = new ClientTagDocument { Name = mapping.Source, Address = mapping.Source };
                    client.Tags.Add(remote);
                }
                foreach (var device in doc.Devices)
                {
                    var tag = device.Tags.FirstOrDefault(t => string.Equals($"{device.Name}/{t.Name}", mapping.Target, StringComparison.OrdinalIgnoreCase));
                    if (tag == null || !string.IsNullOrEmpty(tag.ClientId)) continue;
                    remote.DataType = tag.DataType;
                    tag.ClientId = client.Id;
                    tag.ClientTagId = remote.Id;
                }
            }
            client.Mappings.Clear();
        }
    }
}
