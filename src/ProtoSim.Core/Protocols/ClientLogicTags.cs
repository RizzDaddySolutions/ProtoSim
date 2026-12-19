using System.Globalization;
using ProtoSim.Core.Data;
using ProtoSim.Core.Simulation;

namespace ProtoSim.Core.Protocols;

/// <summary>Stable, namespaced references and typed logic bindings for client tags.</summary>
public sealed class ClientLogicTags
{
    private const string Prefix = "@client/";
    private Dictionary<(ClientSession, ClientTag), SimTag> _facades = [];
    private volatile Dictionary<string, SimTag> _map = new(StringComparer.Ordinal);

    public IReadOnlyList<string> References { get; private set; } = [];

    private static string Key(ClientSession client, ClientTag tag) =>
        Prefix + Uri.EscapeDataString(client.Id) + "/" + Uri.EscapeDataString(tag.Id);

    /// <summary>The identity portion survives client and tag renames; the suffix makes picker entries readable.</summary>
    public static string Reference(ClientSession client, ClientTag tag) =>
        Key(client, tag) + "/" + SafeLabel(client.Name) + "/" + SafeLabel(tag.Name);

    private static string SafeLabel(string name) => name.Replace("{", "%7B").Replace("}", "%7D");

    public SimTag? Find(string reference)
    {
        if (!reference.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return null;
        int first = reference.IndexOf('/', Prefix.Length);
        if (first < 0) return null;
        int end = reference.IndexOf('/', first + 1);
        string key = Prefix + reference[Prefix.Length..(end < 0 ? reference.Length : end)];
        return _map.GetValueOrDefault(key);
    }

    public void Refresh(IEnumerable<ClientSession> clients)
    {
        var next = new Dictionary<(ClientSession, ClientTag), SimTag>();
        var map = new Dictionary<string, SimTag>(StringComparer.Ordinal);
        var references = new List<string>();
        foreach (var client in clients)
        foreach (var tag in client.Tags)
        {
            var pair = (client, tag);
            if (!_facades.TryGetValue(pair, out var facade))
                facade = new SimTag { Binding = new Binding(client, tag) };
            facade.Name = tag.Name;
            facade.Address = tag.Address;
            facade.DataType = tag.DataType;
            if (!map.TryAdd(Key(client, tag), facade)) continue;
            next[pair] = facade;
            references.Add(Reference(client, tag));
        }
        _facades = next;
        _map = map;
        References = references;
    }

    private sealed class Binding(ClientSession client, ClientTag tag) : ITagBinding, ILogicWriteValidation
    {
        public TagDataType DataType => tag.DataType;

        public object Read()
        {
            EnsurePresent();
            if (tag.HasError) throw new InvalidOperationException(tag.Error);
            var value = tag.Value ?? throw new InvalidOperationException("No remote value yet.");
            if (value is string text && !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                throw new InvalidOperationException("The remote tag value is not numeric.");
            return value;
        }

        public void EnsureWritable()
        {
            EnsurePresent();
            if (tag.HasError) throw new InvalidOperationException(tag.Error);
            if (tag.Value == null) throw new InvalidOperationException("No remote value yet.");
            if (!tag.Writable) throw new InvalidOperationException("The remote tag is read-only.");
        }

        public void Write(object value)
        {
            EnsureWritable();
            client.QueueWrite(tag, value);
        }

        private void EnsurePresent()
        {
            if (!client.Tags.Contains(tag)) throw new InvalidOperationException("The remote tag was removed.");
        }
    }
}
