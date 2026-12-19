using System.Xml.Linq;
using ProtoSim.Core.Data;
using ProtoSim.Core.Diagnostics;
using ProtoSim.Core.Protocols;

namespace ProtoSim.Protocols.Iec61499;

/// <summary>Answers IEC 61499 management commands against a <see cref="Iec61499DataModel"/>.</summary>
internal sealed class Iec61499Handler(Iec61499Settings settings, Iec61499DataModel model, ITrafficLog log)
{
    /// <summary>Runs one command and returns the XML response.</summary>
    public string Handle(string destination, string xml, string remote, out bool isError)
    {
        XElement request;
        try
        {
            request = Iec61499Wire.ParseXml(xml);
        }
        catch (FormatException)
        {
            isError = true;
            return Error("0", Iec61499Reason.UnsupportedCmd);
        }

        var id = Iec61499Wire.Attr(request, "ID") ?? "0";
        var action = (Iec61499Wire.Attr(request, "Action") ?? string.Empty).ToUpperInvariant();
        var child = request.Elements().FirstOrDefault();
        var dst = destination.Trim();

        if (dst.Length > 0 && !model.HasResource(dst))
        {
            isError = true;
            return Error(id, Iec61499Reason.InvalidDst);
        }

        string? reason;
        XElement? body = null;
        switch (action, child?.Name.LocalName)
        {
            case ("WRITE", "Connection"):
                reason = Write(dst, child!, remote);
                break;
            case ("CREATE", "Watch"):
                reason = WithPin(dst, Iec61499Wire.Attr(child!, "Source"), (key, _) => model.Watches[key] = 0);
                break;
            case ("DELETE", "Watch"):
                reason = WithPin(dst, Iec61499Wire.Attr(child!, "Source"), (key, _) => model.Watches.TryRemove(key, out byte _));
                break;
            case ("READ", "Watches"):
                body = ReadWatches(dst);
                reason = null;
                break;
            case ("QUERY", "FB"):
                body = QueryFbs(dst);
                reason = null;
                break;
            case ("START" or "STOP" or "RESET" or "KILL", _) when settings.AcceptLifecycleCommands:
                log.Info(remote, $"{action} {(dst.Length == 0 ? "device" : dst)} accepted (no effect on the simulation)");
                reason = null;
                break;
            default:
                reason = Iec61499Reason.UnsupportedCmd;
                break;
        }

        isError = reason != null;
        if (reason != null) return Error(id, reason);
        var response = new XElement("Response", new XAttribute("ID", id));
        if (body != null) response.Add(body);
        return Iec61499Wire.ToXml(response);
    }

    public static string Error(string id, string reason) =>
        Iec61499Wire.ToXml(new XElement("Response", new XAttribute("ID", id), new XAttribute("Reason", reason)));

    private string? WithPin(string dst, string? path, Action<string, NamedTag> action)
    {
        Iec61499Address a;
        try { a = Iec61499Address.Resolve(dst, path); }
        catch (FormatException) { return Iec61499Reason.InvalidObject; }
        var tag = model.Store.Find(a.Key);
        if (tag == null) return Iec61499Reason.NoSuchObject;
        action(tag.Name, tag);
        return null;
    }

    private string? Write(string dst, XElement connection, string remote)
    {
        var source = Iec61499Wire.Attr(connection, "Source") ?? string.Empty;
        var force = Iec61499Wire.Attr(connection, "force");
        string? result = null;
        var reason = WithPin(dst, Iec61499Wire.Attr(connection, "Destination"), (key, tag) =>
        {
            if (!tag.ClientWritable)
            {
                log.Warn(remote, $"Write to {key} refused: the tag is not Writeable");
                result = Iec61499Reason.InvalidOperation;
                return;
            }

            if (source == "$e")
            {
                // Event input: counts triggers on numeric tags, toggles Bool tags.
                switch (tag.DataType)
                {
                    case TagDataType.String:
                        result = Iec61499Reason.InvalidOperation;
                        return;
                    case TagDataType.Bool:
                        tag.Write(tag.Value is not true);
                        break;
                    default:
                        tag.Write(ValueConverter.ToDouble(tag.Value) + 1);
                        break;
                }
                log.Info(remote, $"Event {key} triggered");
                return;
            }

            if (string.Equals(force, "false", StringComparison.OrdinalIgnoreCase))
            {
                model.Forced.TryRemove(key, out _);
                log.Info(remote, $"{key} unforced");
                if (source.Length == 0) return;
            }

            object value;
            try
            {
                value = ValueConverter.Coerce(Iec61499Literal.Parse(source), tag.DataType);
            }
            catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
            {
                result = Iec61499Reason.UnsupportedType;
                return;
            }

            if (string.Equals(force, "true", StringComparison.OrdinalIgnoreCase))
            {
                model.Forced[key] = 0;
            }

            tag.Write(value);
        });
        return reason ?? result;
    }

    /// <summary>The 4diac FORTE watch report: Watches / Resource / FB / Port / Data.</summary>
    private XElement ReadWatches(string dst)
    {
        var watches = new XElement("Watches");
        var pins = model.Watches.Keys
            .Select(k => model.Store.Find(k))
            .Where(t => t != null)
            .Select(t => (Tag: t!, Address: Iec61499Address.Parse(t!.Name)))
            .Where(x => dst.Length == 0 || x.Address.Resource.Equals(dst, StringComparison.OrdinalIgnoreCase));
        foreach (var res in pins.GroupBy(x => x.Address.Resource, StringComparer.OrdinalIgnoreCase))
        {
            var r = new XElement("Resource", new XAttribute("name", res.Key));
            foreach (var fb in res.GroupBy(x => x.Address.Fb, StringComparer.OrdinalIgnoreCase))
            {
                var f = new XElement("FB", new XAttribute("name", fb.Key));
                foreach (var (tag, address) in fb)
                {
                    f.Add(new XElement("Port", new XAttribute("name", address.Pin),
                        new XElement("Data",
                            new XAttribute("value", Iec61499Literal.Format(tag.Value, tag.DataType)),
                            new XAttribute("forced", model.Forced.ContainsKey(tag.Name) ? "true" : "false"))));
                }
                r.Add(f);
            }
            watches.Add(r);
        }
        return watches;
    }

    private XElement QueryFbs(string dst)
    {
        var list = new XElement("FBList");
        if (dst.Length == 0)
        {
            foreach (var r in model.Resources()) list.Add(new XElement("FB", new XAttribute("name", r), new XAttribute("type", "EMB_RES")));
        }
        else
        {
            foreach (var fb in model.FbsOf(dst)) list.Add(new XElement("FB", new XAttribute("name", fb), new XAttribute("type", settings.FbTypeName)));
        }
        return list;
    }
}

/// <summary>A simulated IEC 61499 device: the management interface over TCP (port 61499) for reading and writing FB pins.</summary>
public sealed class Iec61499Device : TcpFrameServer
{
    private readonly Iec61499Handler _handler;

    public Iec61499Device(Iec61499Settings settings, Iec61499DataModel model, ServerContext context) : base(settings, context)
    {
        _handler = new Iec61499Handler(settings, model, context.Log);
    }

    protected override string ProtocolName => "IEC 61499 management";

    protected override TcpSession CreateSession(string remoteEndPoint) => new Session(this, remoteEndPoint);

    private sealed class Session(Iec61499Device server, string remote) : TcpSession
    {
        public override async ValueTask<byte[]?> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
        {
            string? destination, xml;
            try
            {
                destination = await Iec61499Wire.ReadStringAsync(stream, cancellationToken);
                if (destination == null) return null;
                xml = await Iec61499Wire.ReadStringAsync(stream, cancellationToken) ?? throw new EndOfStreamException();
            }
            catch (FormatException ex)
            {
                throw new ProtocolFrameException(ex.Message);
            }
            return Iec61499Wire.EncodeRequest(destination, xml);
        }

        public override FrameResult Process(byte[] request)
        {
            var strings = Iec61499Wire.DecodeStrings(request);
            var xml = server._handler.Handle(strings[0], strings[1], remote, out bool isError);
            return new FrameResult(Iec61499Wire.EncodeString(xml), isError);
        }

        public override byte[]? BuildFault(byte[] request, int errorCode)
        {
            var strings = Iec61499Wire.DecodeStrings(request);
            string id = "0";
            try { id = Iec61499Wire.Attr(Iec61499Wire.ParseXml(strings[1]), "ID") ?? "0"; } catch (FormatException) { }
            return Iec61499Wire.EncodeString(Iec61499Handler.Error(id, Iec61499Reason.FromErrorCode(errorCode)));
        }

        public override string Describe(byte[] frame, bool isRequest) => Iec61499Wire.Describe(frame, isRequest);
    }
}
