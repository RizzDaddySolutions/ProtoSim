using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ProtoSim.Protocols.Iec61499;

/// <summary>
/// Framing of the IEC 61499 management protocol (the compliance profile used by FBDK and Eclipse 4diac FORTE).
/// Every string is sent as the ASN.1 compact encoding of a STRING: tag 0x50, a 2-byte big-endian length, then the bytes.
/// A request is two strings, the destination (empty for the device, else a resource name) and the XML command;
/// a response is one string holding the XML reply.
/// </summary>
internal static class Iec61499Wire
{
    public const byte StringTag = 0x50;
    public const int DefaultPort = 61499;

    public static byte[] EncodeString(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length > ushort.MaxValue) throw new FormatException($"Management messages are limited to {ushort.MaxValue} bytes.");
        var frame = new byte[bytes.Length + 3];
        frame[0] = StringTag;
        frame[1] = (byte)(bytes.Length >> 8);
        frame[2] = (byte)bytes.Length;
        bytes.CopyTo(frame, 3);
        return frame;
    }

    public static byte[] EncodeRequest(string destination, string xml) => [.. EncodeString(destination), .. EncodeString(xml)];

    /// <summary>Splits a frame into its strings. Throws <see cref="FormatException"/> when it isn't a sequence of STRINGs.</summary>
    public static List<string> DecodeStrings(ReadOnlySpan<byte> frame)
    {
        var list = new List<string>();
        int i = 0;
        while (i < frame.Length)
        {
            if (frame.Length - i < 3) throw new FormatException("Truncated string header.");
            if (frame[i] != StringTag) throw new FormatException($"Expected STRING tag 0x50, got 0x{frame[i]:X2}.");
            int len = (frame[i + 1] << 8) | frame[i + 2];
            if (frame.Length - i - 3 < len) throw new FormatException("Truncated string.");
            list.Add(Encoding.UTF8.GetString(frame.Slice(i + 3, len)));
            i += 3 + len;
        }
        return list;
    }

    /// <summary>Reads one STRING. Null when the stream ended cleanly before its first byte.</summary>
    public static async ValueTask<string?> ReadStringAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[3];
        int n = await stream.ReadAtLeastAsync(header, 3, false, ct);
        if (n == 0) return null;
        if (n < 3) throw new EndOfStreamException();
        if (header[0] != StringTag) throw new FormatException($"Expected STRING tag 0x50, got 0x{header[0]:X2}.");
        var body = new byte[(header[1] << 8) | header[2]];
        if (body.Length > 0 && await stream.ReadAtLeastAsync(body, body.Length, false, ct) < body.Length) throw new EndOfStreamException();
        return Encoding.UTF8.GetString(body);
    }

    public static string ToXml(XElement e) => e.ToString(SaveOptions.DisableFormatting);

    public static XElement ParseXml(string xml)
    {
        try { return XElement.Parse(xml); }
        catch (XmlException ex) { throw new FormatException($"Not a management command: {ex.Message}"); }
    }

    /// <summary>Attribute by name, ignoring case (runtimes differ: Name/name, Value/value).</summary>
    public static string? Attr(XElement e, string name) =>
        e.Attributes().FirstOrDefault(a => string.Equals(a.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))?.Value;

    public static IEnumerable<XElement> Children(XElement e, string name) =>
        e.Elements().Where(c => string.Equals(c.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>One-line summary of a request or response for the traffic log.</summary>
    public static string Describe(ReadOnlySpan<byte> frame, bool isRequest)
    {
        try
        {
            var strings = DecodeStrings(frame);
            if (isRequest && strings.Count == 2)
            {
                var dst = strings[0].Length == 0 ? "device" : strings[0];
                return $"→ {dst}: {Summarize(strings[1])}";
            }
            return strings.Count == 1 ? Summarize(strings[0]) : $"{strings.Count} strings";
        }
        catch (FormatException ex)
        {
            return $"Malformed: {ex.Message}";
        }
    }

    private static string Summarize(string xml)
    {
        XElement e;
        try { e = XElement.Parse(xml); }
        catch (XmlException) { return xml.Length > 120 ? xml[..120] + "…" : xml; }
        var id = Attr(e, "ID");
        if (e.Name.LocalName.Equals("Response", StringComparison.OrdinalIgnoreCase))
        {
            var reason = Attr(e, "Reason");
            var child = e.Elements().FirstOrDefault();
            return reason != null ? $"Response {id}: {reason}" : child == null ? $"Response {id}: OK" : $"Response {id}: {child.Name.LocalName}";
        }
        var action = Attr(e, "Action") ?? e.Name.LocalName;
        var c = e.Elements().FirstOrDefault();
        if (c == null) return $"{action} {id}";
        var src = Attr(c, "Source");
        var dst = Attr(c, "Destination");
        var name = Attr(c, "Name");
        return c.Name.LocalName switch
        {
            "Connection" when action.Equals("WRITE", StringComparison.OrdinalIgnoreCase) =>
                src == "$e" ? $"WRITE {id} trigger {dst}" : $"WRITE {id} {dst} = {src}{(Attr(c, "force") is { } f ? $" (force={f})" : "")}",
            "Watch" => $"{action} {id} watch {src}",
            "Watches" => $"{action} {id} watches",
            _ => $"{action} {id} {c.Name.LocalName}{(name != null ? " " + name : src != null ? $" {src} → {dst}" : "")}",
        };
    }
}

/// <summary>Standard reasons a management command fails (IEC 61499-1 / FBDK).</summary>
internal static class Iec61499Reason
{
    public const string NotReady = "NOT_READY";
    public const string UnsupportedCmd = "UNSUPPORTED_CMD";
    public const string UnsupportedType = "UNSUPPORTED_TYPE";
    public const string NoSuchObject = "NO_SUCH_OBJECT";
    public const string InvalidObject = "INVALID_OBJECT";
    public const string InvalidOperation = "INVALID_OPERATION";
    public const string InvalidState = "INVALID_STATE";
    public const string InvalidDst = "INVALID_DST";

    /// <summary>Fault injection: maps the Modbus-style error code setting onto a reason.</summary>
    public static string FromErrorCode(int code) => code switch
    {
        1 => UnsupportedCmd,
        2 => NoSuchObject,
        3 => UnsupportedType,
        4 => InvalidState,
        6 => NotReady,
        _ => InvalidOperation,
    };
}

/// <summary>
/// A function block pin: <c>Resource.FB.Pin</c>. The first part is the resource, the last the pin (input, output or
/// internal variable), and everything between is the FB instance path, which may itself contain dots for FBs inside
/// subapplications or composites (<c>RES0.Line1.Pump.START</c>).
/// </summary>
internal readonly record struct Iec61499Address(string Resource, string Fb, string Pin)
{
    public const string Help =
        "Resource.FB.Pin, e.g. RES0.PumpCtl.SPEED_SP: the resource the FB runs in, the FB instance name, then the input, " +
        "output or internal variable. FBs inside subapplications use the full path, e.g. RES0.Line1.Pump.START. " +
        "Values travel as IEC 61131-3 literals (TRUE, 42, 3.5, 'text', T#100ms).";

    /// <summary>The pin relative to its resource, as management commands name it: FB.Pin.</summary>
    public string FbPin => $"{Fb}.{Pin}";

    public string Key => $"{Resource}.{Fb}.{Pin}";

    public override string ToString() => Key;

    public static Iec61499Address Parse(string? text)
    {
        var parts = (text ?? string.Empty).Trim().Split('.');
        if (parts.Length < 3)
            throw new FormatException($"'{text}' is not a function block pin. {Help}");
        foreach (var p in parts)
        {
            if (p.Length == 0 || !p.All(c => char.IsLetterOrDigit(c) || c == '_'))
                throw new FormatException($"'{text}' has an empty or invalid name part; use letters, digits and underscores. {Help}");
        }
        return new Iec61499Address(parts[0], string.Join('.', parts[1..^1]), parts[^1]);
    }

    /// <summary>A pin named by a management command: <paramref name="path"/> is FB.Pin within <paramref name="resource"/>,
    /// or Resource.FB.Pin when the command went to the device.</summary>
    public static Iec61499Address Resolve(string resource, string? path) =>
        Parse(string.IsNullOrEmpty(resource) ? path : $"{resource}.{path}");
}

/// <summary>IEC 61131-3 literals, the text form values take in management commands.</summary>
internal static class Iec61499Literal
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>The literal for a value of a tag of the given type: TRUE, 42, 3.5, 'it$'s'.</summary>
    public static string Format(object? value, Core.Data.TagDataType type)
    {
        switch (type)
        {
            case Core.Data.TagDataType.Bool:
                return Core.Data.ValueConverter.Coerce(value, type) is true ? "TRUE" : "FALSE";
            case Core.Data.TagDataType.String:
                return Quote(Convert.ToString(value, Inv) ?? string.Empty);
            case Core.Data.TagDataType.Float32:
            {
                var f = (float)Core.Data.ValueConverter.Coerce(value, type);
                return Real(f.ToString("R", Inv));
            }
            case Core.Data.TagDataType.Float64:
            {
                var d = (double)Core.Data.ValueConverter.Coerce(value, type);
                return Real(d.ToString("R", Inv));
            }
            default:
                return Convert.ToString(Core.Data.ValueConverter.Coerce(value, type), Inv)!;
        }
    }

    private static string Real(string s) => s.Any(c => c == '.' || char.IsLetter(c)) ? s : s + ".0";

    public static string Quote(string s)
    {
        var sb = new StringBuilder("'");
        foreach (var c in s)
        {
            sb.Append(c switch
            {
                '$' => "$$",
                '\'' => "$'",
                '\n' => "$N",
                '\r' => "$R",
                '\t' => "$T",
                '\f' => "$P",
                _ => c.ToString(),
            });
        }
        return sb.Append('\'').ToString();
    }

    /// <summary>
    /// Parses a literal into bool, long, double or string. Accepts typed literals (INT#5, REAL#2.5), based integers
    /// (16#FF, 2#1010), underscores in numbers, quoted strings with $ escapes, and durations (T#1s500ms → milliseconds).
    /// Anything unrecognised comes back as the trimmed text.
    /// </summary>
    public static object Parse(string? text)
    {
        var s = (text ?? string.Empty).Trim();
        if (s.Length == 0) return string.Empty;
        if (s.Length >= 2 && (s[0] == '\'' && s[^1] == '\'' || s[0] == '"' && s[^1] == '"')) return Unquote(s[1..^1]);
        if (s.Equals("TRUE", StringComparison.OrdinalIgnoreCase)) return true;
        if (s.Equals("FALSE", StringComparison.OrdinalIgnoreCase)) return false;

        int hash = s.IndexOf('#');
        if (hash > 0)
        {
            var prefix = s[..hash].ToUpperInvariant();
            var rest = s[(hash + 1)..];
            if (prefix is "T" or "TIME" or "LT" or "LTIME") return Duration(rest) ?? (object)s;
            if (prefix is "2" or "8" or "16")
            {
                try { return Convert.ToInt64(rest.Replace("_", ""), int.Parse(prefix, Inv)); }
                catch (Exception ex) when (ex is FormatException or OverflowException) { return s; }
            }
            if (prefix.All(char.IsAsciiLetter) && prefix is not ("D" or "DATE" or "TOD" or "TIME_OF_DAY" or "DT" or "DATE_AND_TIME" or "LDT" or "LTOD" or "LD"))
            {
                var inner = Parse(rest);
                if (prefix is "BOOL" && inner is long l) return l != 0;
                return inner;
            }
            return s;
        }

        var n = s.Replace("_", "");
        if (long.TryParse(n, NumberStyles.AllowLeadingSign, Inv, out var i)) return i;
        if (ulong.TryParse(n, NumberStyles.None, Inv, out var u)) return (double)u;
        if (double.TryParse(n, NumberStyles.Float, Inv, out var d)) return d;
        return s;
    }

    private static string Unquote(string s)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '$' || i == s.Length - 1) { sb.Append(s[i]); continue; }
            var c = s[++i];
            switch (char.ToUpperInvariant(c))
            {
                case 'N': case 'L': sb.Append('\n'); break;
                case 'R': sb.Append('\r'); break;
                case 'T': sb.Append('\t'); break;
                case 'P': sb.Append('\f'); break;
                default:
                    if (Uri.IsHexDigit(c) && i + 1 < s.Length && Uri.IsHexDigit(s[i + 1]))
                    {
                        sb.Append((char)Convert.ToInt32(s.Substring(i, 2), 16));
                        i++;
                    }
                    else sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>A duration such as 1d2h3m4s5ms or 1.5s, in milliseconds (long when whole).</summary>
    private static object? Duration(string text)
    {
        var s = text.Replace("_", "").Trim().ToLowerInvariant();
        bool negative = s.StartsWith('-');
        if (negative) s = s[1..];
        double ms = 0;
        int i = 0;
        bool any = false;
        while (i < s.Length)
        {
            int start = i;
            while (i < s.Length && (char.IsAsciiDigit(s[i]) || s[i] == '.')) i++;
            if (start == i || !double.TryParse(s[start..i], NumberStyles.Float, Inv, out var number)) return null;
            int u = i;
            while (i < s.Length && char.IsAsciiLetter(s[i])) i++;
            double scale = s[u..i] switch
            {
                "d" => 86_400_000,
                "h" => 3_600_000,
                "m" => 60_000,
                "s" => 1000,
                "ms" => 1,
                "us" => 0.001,
                "ns" => 0.000001,
                _ => double.NaN,
            };
            if (double.IsNaN(scale)) return null;
            ms += number * scale;
            any = true;
        }
        if (!any) return null;
        if (negative) ms = -ms;
        return ms == Math.Floor(ms) && Math.Abs(ms) < long.MaxValue ? (object)(long)ms : ms;
    }
}
