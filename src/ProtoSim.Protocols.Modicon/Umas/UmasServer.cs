using System.Buffers.Binary;
using System.Text;
using ProtoSim.Protocols.Modicon.Plc;

namespace ProtoSim.Protocols.Modicon.Umas;

/// <summary>
/// Answers Schneider's UMAS requests (Modbus function code 90) the way an M580 does, as far as the protocol is publicly
/// documented (Apache PLC4X's UMAS driver, Kaspersky ICS CERT's analysis): identification, the connect handshake,
/// the data dictionary (variable and type names), variable reads and writes, monitoring, and start/stop.
/// UMAS payloads are little-endian.
/// </summary>
/// <remarks>
/// Memory blocks used in the data dictionary: 1 = unlocated variables, 2 = %MW (byte offsets), 3 = %M (bit numbers),
/// 4 = topological word I/O, 5 = topological bit I/O, 6 = %SW, 7 = %S, 8 = %KW.
/// </remarks>
public sealed class UmasServer
{
    public const byte FunctionCode = 0x5A;
    public const byte Ok = 0xFE;
    public const byte Error = 0xFD;
    public const ushort MaxFrameSize = 1024;
    public const ushort CustomTypeBase = 0x1A;
    public const ushort SymbolTableBlock = 0xFFFF;

    private readonly M580DataModel _model;
    private readonly object _gate = new();
    private byte _reservation;
    private readonly List<(ushort Block, ushort Offset, int Size)> _monitored = [];

    // Data dictionary, rebuilt when the program changes.
    private long _dictionaryVersion = -1;
    private readonly List<PlcType> _customTypes = [];
    private readonly Dictionary<PlcType, ushort> _typeIds = [];
    private readonly List<Symbol> _symbols = [];
    private uint _hash1, _hash2;

    internal UmasServer(M580DataModel model) => _model = model;

    private sealed record Symbol(string Name, ushort TypeId, ushort Block, uint Offset, int Size);

    /// <summary>The project checksum clients send with every variable read and write (sum of the two block 0x30 hashes).</summary>
    public uint ProjectCrc
    {
        get
        {
            lock (_gate)
            {
                EnsureDictionary();
                return unchecked(_hash1 + _hash2);
            }
        }
    }

    /// <summary>Hardware id reported in memory block 0x30 and expected back in data dictionary requests.</summary>
    public const uint HardwareId = 0x0611_0207;

    public byte[]? Process(byte[] pdu)
    {
        if (pdu.Length < 3) return null;
        byte pairing = pdu[1];
        byte code = pdu[2];
        var data = pdu.AsSpan(3);
        try
        {
            lock (_gate)
            {
                EnsureDictionary();
                return code switch
                {
                    0x01 => OkResponse(pairing, InitComms()),
                    0x02 => OkResponse(pairing, PlcIdent()),
                    0x03 => OkResponse(pairing, ProjectInfo(data)),
                    0x04 => OkResponse(pairing, PlcStatus()),
                    0x06 => OkResponse(pairing, new byte[8]),
                    0x0A => OkResponse(pairing, data.ToArray()),
                    0x10 => OkResponse(pairing, TakeReservation()),
                    0x11 => Release(pairing),
                    0x12 => OkResponse(pairing, []),
                    0x20 => OkResponse(pairing, ReadMemoryBlock(data)),
                    0x22 => OkResponse(pairing, ReadVariables(data)),
                    0x23 => OkResponse(pairing, WriteVariables(data)),
                    0x26 => OkResponse(pairing, DataDictionary(data)),
                    0x40 => StartStop(pairing, run: true),
                    0x41 => StartStop(pairing, run: false),
                    0x50 => OkResponse(pairing, Monitor(data)),
                    0x58 => OkResponse(pairing, []),
                    _ => ErrorResponse(pairing, 0x02),
                };
            }
        }
        catch (UmasException ex)
        {
            return ErrorResponse(pairing, ex.Code);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException or InvalidCastException)
        {
            return ErrorResponse(pairing, 0x03);
        }
    }

    private sealed class UmasException(byte code) : Exception
    {
        public byte Code { get; } = code;
    }

    private static byte[] OkResponse(byte pairing, byte[] payload)
    {
        var r = new byte[3 + payload.Length];
        r[0] = FunctionCode;
        r[1] = pairing;
        r[2] = Ok;
        payload.CopyTo(r, 3);
        return r;
    }

    private static byte[] ErrorResponse(byte pairing, byte code) => [FunctionCode, pairing, Error, code, 0x00];

    // ---- Identification and handshake ----

    private string HostName => string.IsNullOrWhiteSpace(_model.Settings.PlcName) ? "M580" : _model.Settings.PlcName.Trim();

    private byte[] InitComms()
    {
        var w = new Writer();
        w.U16(MaxFrameSize);
        w.U16(0x0410);          // firmware version 4.10
        w.U32(0);
        w.U32(0x0000_0004);
        w.Str8(HostName);
        return w.ToArray();
    }

    private byte[] PlcIdent()
    {
        var w = new Writer();
        w.U16(0x0000);          // range
        w.U32(HardwareId);      // ident
        w.U16(0x0605);          // model family: M580
        w.U16(0x0410);          // comVersion
        w.U16(0x0000);          // comPatch
        w.U16(0x0410);          // intVersion
        w.U16(0x0001);          // hardwareVersion
        w.U32(0);               // crashCode
        w.U16(0);
        w.Str8(HostName);
        w.U8(1);                // memory banks
        w.U8(0x01);             // RAM of the CPU
        w.U8(0x00);
        w.U16(0x0000);
        w.U32((uint)Math.Max(_model.Runtime.Unlocated.Length, 4096));
        return w.ToArray();
    }

    private byte[] ProjectInfo(ReadOnlySpan<byte> data)
    {
        // The content of these replies isn't publicly documented and clients only check that one arrives.
        // Reply with the project name and the import time.
        var w = new Writer();
        w.U8(data.Length > 0 ? data[0] : (byte)0);
        w.U32(ProjectCrc);
        var name = _model.Runtime.Source.ProjectName;
        w.Str8(name.Length > 64 ? name[..64] : name);
        var t = _model.Settings.ProgramImportedUtc ?? DateTime.UnixEpoch;
        w.U16((ushort)t.Year);
        w.U8((byte)t.Month);
        w.U8((byte)t.Day);
        w.U8((byte)t.Hour);
        w.U8((byte)t.Minute);
        w.U8((byte)t.Second);
        return w.ToArray();
    }

    private byte[] PlcStatus()
    {
        var w = new Writer();
        w.U8(0);
        w.U16(0);
        w.U8(2);
        w.U32(ProjectCrc);
        w.U32(_model.IsRunning ? 2u : 1u);   // 2 = RUN, 1 = STOP
        return w.ToArray();
    }

    private byte[] TakeReservation()
    {
        _reservation = (byte)Random.Shared.Next(1, 256);
        return [_reservation];
    }

    private byte[] Release(byte pairing)
    {
        _reservation = 0;
        return OkResponse(pairing, []);
    }

    private byte[] StartStop(byte pairing, bool run)
    {
        if (run) _model.Run();
        else _model.Stop();
        return OkResponse(pairing, []);
    }

    private byte[] ReadMemoryBlock(ReadOnlySpan<byte> data)
    {
        if (data.Length < 9) throw new UmasException(0x03);
        byte range = data[0];
        ushort block = BinaryPrimitives.ReadUInt16LittleEndian(data[1..]);
        ushort offset = BinaryPrimitives.ReadUInt16LittleEndian(data[3..]);
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(data[7..]);
        count = (ushort)Math.Min((int)count, MaxFrameSize - 8);
        var content = new byte[Math.Max(count + offset, 17)];
        if (block == 0x30)
        {
            // range(2) notSure(2) index(1) hardwareId(4) hash1(4) hash2(4)
            BinaryPrimitives.WriteUInt32LittleEndian(content.AsSpan(5), HardwareId);
            BinaryPrimitives.WriteUInt32LittleEndian(content.AsSpan(9), _hash1);
            BinaryPrimitives.WriteUInt32LittleEndian(content.AsSpan(13), _hash2);
        }
        var w = new Writer();
        w.U8(range);
        w.U16(count);
        w.Bytes(content.AsSpan(offset, count));
        return w.ToArray();
    }

    // ---- Variables ----

    private static int SizeOfIndex(int index) => index switch { 1 => 1, 2 => 2, 3 => 4, 4 => 8, _ => throw new UmasException(0x03) };

    private byte[] ReadVariables(ReadOnlySpan<byte> data)
    {
        if (data.Length < 5) throw new UmasException(0x03);
        int count = data[4];
        int p = 5;
        var w = new Writer();
        lock (_model.Sync)
        {
            for (int i = 0; i < count; i++)
            {
                byte kind = data[p];
                bool isArray = (kind >> 4) != 0;
                int size = SizeOfIndex(kind & 0x0F);
                ushort block = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 1)..]);
                ushort baseOffset = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 4)..]);
                byte offset = data[p + 6];
                p += 7;
                if (isArray)
                {
                    size *= BinaryPrimitives.ReadUInt16LittleEndian(data[p..]);
                    p += 2;
                }
                uint address = (uint)baseOffset << 8 | offset;
                ReadBytes(block, address, size, w);
                if (w.Length > MaxFrameSize - 3) throw new UmasException(0x04);
            }
        }
        return w.ToArray();
    }

    private byte[] WriteVariables(ReadOnlySpan<byte> data)
    {
        if (data.Length < 5) throw new UmasException(0x03);
        int count = data[4];
        int p = 5;
        lock (_model.Sync)
        {
            for (int i = 0; i < count; i++)
            {
                byte kind = data[p];
                bool isArray = (kind >> 4) != 0;
                int size = SizeOfIndex(kind & 0x0F);
                ushort block = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 1)..]);
                ushort low = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 3)..]);
                ushort high = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 5)..]);
                p += 7;
                if (isArray)
                {
                    size *= BinaryPrimitives.ReadUInt16LittleEndian(data[p..]);
                    p += 2;
                }
                uint address = (uint)high << 16 | low;
                WriteBytes(block, address, data.Slice(p, size));
                p += size;
            }
        }
        return [];
    }

    private Space SpaceOf(ushort block)
    {
        var rt = _model.Runtime;
        return block switch
        {
            1 => rt.Unlocated,
            2 => rt.Words,
            3 => rt.Bits,
            4 => rt.IoBytes,
            5 => rt.IoBits,
            6 => rt.SystemWords,
            7 => rt.SystemBits,
            8 => rt.ConstantWords,
            _ => throw new UmasException(0x05),
        };
    }

    private static ushort BlockOf(Space space, PlcRuntime rt) =>
        space == rt.Unlocated ? (ushort)1 : space == rt.Words ? (ushort)2 : space == rt.Bits ? (ushort)3 : space == rt.IoBytes ? (ushort)4
        : space == rt.IoBits ? (ushort)5 : space == rt.SystemWords ? (ushort)6 : space == rt.SystemBits ? (ushort)7 : (ushort)8;

    private void ReadBytes(ushort block, uint address, int size, Writer w)
    {
        var space = SpaceOf(block);
        if (address + (uint)size > (uint)space.Length) throw new UmasException(0x05);
        for (int i = 0; i < size; i++)
            w.U8(space is ByteSpace bs ? bs.Get((int)address + i) : ((BitSpace)space).Get((int)address + i) ? (byte)1 : (byte)0);
    }

    private void WriteBytes(ushort block, uint address, ReadOnlySpan<byte> bytes)
    {
        var space = SpaceOf(block);
        if (block is 6 or 7 or 8) throw new UmasException(0x06); // system and constant memory are read-only for clients
        if (address + (uint)bytes.Length > (uint)space.Length) throw new UmasException(0x05);
        if (!_model.Settings.AllowWrites) throw new UmasException(0x06);
        for (int i = 0; i < bytes.Length; i++)
        {
            if (space is ByteSpace bs) bs.Set((int)address + i, bytes[i]);
            else ((BitSpace)space).Set((int)address + i, (bytes[i] & 1) != 0);
        }
    }

    // ---- Monitoring (FC 0x50) ----

    private byte[] Monitor(ReadOnlySpan<byte> data)
    {
        if (data.Length < 3) throw new UmasException(0x03);
        int ops = data[2];
        int p = 3;
        var w = new Writer();
        lock (_model.Sync)
        {
            for (int i = 0; i < ops && p < data.Length; i++)
            {
                byte op = data[p++];
                switch (op)
                {
                    case 0x05:
                    {
                        ushort block = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 1)..]);
                        ushort offset = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 3)..]);
                        byte action = data[p + 5];
                        p += 6;
                        _monitored.RemoveAll(m => m.Block == block && m.Offset == offset);
                        if (action == 0x02) _monitored.Add((block, offset, SizeAt(block, offset)));
                        break;
                    }
                    case 0x07:
                        foreach (var (block, offset, size) in _monitored) ReadBytes(block, offset, size, w);
                        break;
                    case 0x09:
                    {
                        ushort block = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 1)..]);
                        ushort offset = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 3)..]);
                        p += 5;
                        int size = SizeAt(block, offset);
                        if (!_monitored.Any(m => m.Block == block && m.Offset == offset)) _monitored.Add((block, offset, size));
                        ReadBytes(block, offset, size, w);
                        break;
                    }
                    case 0x0B:
                        _monitored.Clear();
                        break;
                    default:
                        throw new UmasException(0x03);
                }
            }
        }
        return w.ToArray();
    }

    private int SizeAt(ushort block, uint offset) =>
        _symbols.FirstOrDefault(s => s.Block == block && s.Offset == offset)?.Size ?? 2;

    // ---- Data dictionary (FC 0x26) ----

    private void EnsureDictionary()
    {
        long v = _model.ProgramVersion;
        if (v == _dictionaryVersion) return;
        _dictionaryVersion = v;
        _customTypes.Clear();
        _typeIds.Clear();
        _symbols.Clear();
        PlcRuntime rt;
        lock (_model.Sync) rt = _model.Runtime;
        foreach (var g in rt.Globals)
        {
            var id = TypeId(g.Type);
            _symbols.Add(new Symbol(g.Name, id, BlockOf(g.Loc.Space, rt), (uint)g.Loc.Addr, g.Loc.Space is BitSpace ? 1 : Math.Max(1, g.Type.Size)));
        }
        var xml = Encoding.UTF8.GetBytes(rt.Source.ProjectName + "|" + string.Join(",", _symbols.Select(s => $"{s.Name}:{s.TypeId}:{s.Block}:{s.Offset}")));
        _hash1 = Fnv1a(xml);
        _hash2 = (uint)rt.Source.Sections.Count << 16 | (uint)(rt.Globals.Count & 0xFFFF);
    }

    private static uint Fnv1a(byte[] data)
    {
        uint h = 2166136261;
        foreach (var b in data) h = (h ^ b) * 16777619;
        return h;
    }

    /// <summary>The UMAS type id of a type: a primitive id (below 0x1A) or a custom type (0x1A + index).</summary>
    private ushort TypeId(PlcType type)
    {
        if (type is ElementaryType et)
        {
            ushort? primitive = et.Kind switch
            {
                ElemKind.Bool => 1, ElemKind.Int => 4, ElemKind.UInt => 5, ElemKind.DInt => 6, ElemKind.UDInt => 7,
                ElemKind.Real => 8, ElemKind.String when et.StringLength == 16 => 9, ElemKind.Time => 10, ElemKind.Date => 14,
                ElemKind.Tod => 15, ElemKind.Dt => 16, ElemKind.Byte => 21, ElemKind.Word => 22, ElemKind.DWord => 23,
                ElemKind.EBool => 25,
                _ => null,
            };
            if (primitive is { } p) return p;
        }
        if (_typeIds.TryGetValue(type, out var id)) return id;
        // Register nested types first so their ids exist when this one is described.
        switch (type)
        {
            case ArrayType at: TypeId(at.Element); break;
            case StructType st: foreach (var f in st.Fields) TypeId(f.Type); break;
        }
        id = (ushort)(CustomTypeBase + _customTypes.Count);
        _customTypes.Add(type);
        _typeIds[type] = id;
        return id;
    }

    private static ushort BaseTypeOf(ElementaryType et) => et.Kind switch
    {
        ElemKind.SInt or ElemKind.USInt => 21,
        ElemKind.String => 9,
        ElemKind.LReal or ElemKind.LInt or ElemKind.ULInt or ElemKind.LWord => 23,
        _ => 22,
    };

    private byte[] DataDictionary(ReadOnlySpan<byte> data)
    {
        if (data.Length < 11) throw new UmasException(0x03);
        ushort record = BinaryPrimitives.ReadUInt16LittleEndian(data);
        ushort block = BinaryPrimitives.ReadUInt16LittleEndian(data[7..]);
        ushort offset = BinaryPrimitives.ReadUInt16LittleEndian(data[9..]);
        return record switch
        {
            0xDD03 => DatatypeTable(offset),
            0xDD02 when block == SymbolTableBlock => SymbolTable(offset),
            0xDD02 => TypeDefinition(block),
            _ => throw new UmasException(0x03),
        };
    }

    /// <summary>DD03: range(1) nextAddress(2) unknown(1) count(2), then per type: size(2) unknown(2) class(1) baseType(1) 0x00 name\0.</summary>
    private byte[] DatatypeTable(ushort start)
    {
        var w = new Writer();
        w.U8(0);
        int next = w.Reserve16();
        w.U8(0);
        int countPos = w.Reserve16();
        int count = 0, i = start;
        for (; i < _customTypes.Count; i++)
        {
            var t = _customTypes[i];
            var name = t.Name;
            if (w.Length + 8 + name.Length + 1 > MaxFrameSize - 8) break;
            w.U16((ushort)Math.Min(t.Size, ushort.MaxValue));
            w.U16(0);
            w.U8(t switch { ArrayType => (byte)0x04, StructType => (byte)0x02, _ => (byte)0x00 });
            w.U8(t is ElementaryType et ? (byte)BaseTypeOf(et) : (byte)0);
            w.U8(0);
            w.CStr(name);
            count++;
        }
        w.Patch16(next, i < _customTypes.Count ? (ushort)i : (ushort)0);
        w.Patch16(countPos, (ushort)count);
        return w.ToArray();
    }

    /// <summary>DD02 for block 0xFFFF: range(1) nextAddress(2) unknown(2) count(2), then per variable: type(2) block(2) offset(4) flags(1) 0 name\0.</summary>
    private byte[] SymbolTable(ushort start)
    {
        var w = new Writer();
        w.U8(0);
        int next = w.Reserve16();
        w.U16(0);
        int countPos = w.Reserve16();
        int count = 0, i = start;
        for (; i < _symbols.Count; i++)
        {
            var s = _symbols[i];
            if (w.Length + 10 + s.Name.Length + 1 > MaxFrameSize - 8) break;
            w.U16(s.TypeId);
            w.U16(s.Block);
            w.U32(s.Offset);
            w.U8(0);
            w.U8(0);
            w.CStr(s.Name);
            count++;
        }
        w.Patch16(next, i < _symbols.Count ? (ushort)i : (ushort)0);
        w.Patch16(countPos, (ushort)count);
        return w.ToArray();
    }

    /// <summary>DD02 for a custom type: an array (0x04, element type, dimensions) or a structure (its members).</summary>
    private byte[] TypeDefinition(ushort typeId)
    {
        int index = typeId - CustomTypeBase;
        if (index < 0 || index >= _customTypes.Count) throw new UmasException(0x05);
        var t = _customTypes[index];
        var w = new Writer();
        switch (t)
        {
            case ArrayType at:
                w.U8(0x04);
                w.U16(TypeId(at.Element));
                w.U8(1);
                w.U32(unchecked((uint)at.Low));
                w.U32(unchecked((uint)at.High));
                break;
            case StructType st:
                w.U8(0x02);
                w.U32(0);
                var fields = st is FbType fb
                    ? st.Fields.Where(f => !f.Name.StartsWith("__", StringComparison.Ordinal) && fb.IsVisible(f.Name)).ToList()
                    : st.Fields.ToList();
                w.U16((ushort)fields.Count);
                foreach (var f in fields)
                {
                    w.U16(TypeId(f.Type));
                    w.U16((ushort)f.Offset);
                    w.U16(0);
                    w.U16(0);
                    w.CStr(f.Name);
                }
                break;
            default:
                w.U8(0x00);
                w.U32(0);
                w.U16(0);
                break;
        }
        return w.ToArray();
    }

    /// <summary>Little-endian byte writer.</summary>
    private sealed class Writer
    {
        private readonly List<byte> _b = [];
        public int Length => _b.Count;
        public void U8(byte v) => _b.Add(v);
        public void U16(ushort v) { _b.Add((byte)v); _b.Add((byte)(v >> 8)); }
        public void U32(uint v) { U16((ushort)v); U16((ushort)(v >> 16)); }
        public void Bytes(ReadOnlySpan<byte> v) { foreach (var x in v) _b.Add(x); }
        public void Str8(string s)
        {
            var bytes = Encoding.Latin1.GetBytes(s.Length > 255 ? s[..255] : s);
            U8((byte)bytes.Length);
            Bytes(bytes);
        }
        public void CStr(string s) { Bytes(Encoding.Latin1.GetBytes(s)); U8(0); }
        public int Reserve16() { int p = _b.Count; U16(0); return p; }
        public void Patch16(int pos, ushort v) { _b[pos] = (byte)v; _b[pos + 1] = (byte)(v >> 8); }
        public byte[] ToArray() => [.. _b];
    }
}
