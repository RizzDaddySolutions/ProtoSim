using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using ProtoSim.Protocols.ModbusTcp;

namespace ProtoSim.Protocols.Modicon.Plc;

/// <summary>A memory area the program's variables live in. All access happens under the device's memory lock.</summary>
public abstract class Space
{
    public abstract string Name { get; }
    public abstract int Length { get; }
}

/// <summary>Byte-addressed memory (unlocated variables, %MW words). Multi-byte values are little-endian, as in the PLC.</summary>
public abstract class ByteSpace : Space
{
    public abstract byte Get(int index);
    public abstract void Set(int index, byte value);
}

/// <summary>Bit-addressed memory (%M, %S, discrete I/O): only BOOL and EBOOL live here, one element per bit.</summary>
public abstract class BitSpace : Space
{
    public abstract bool Get(int index);
    public abstract void Set(int index, bool value);
}

public sealed class ArrayByteSpace(string name, int size) : ByteSpace
{
    private byte[] _bytes = new byte[size];

    public override string Name => name;
    public override int Length => _bytes.Length;
    public override byte Get(int index) => _bytes[index];
    public override void Set(int index, byte value) => _bytes[index] = value;
    public byte[] Bytes => _bytes;

    public void Resize(int size)
    {
        if (size > _bytes.Length) Array.Resize(ref _bytes, size);
    }

    public void Clear() => Array.Clear(_bytes);
}

/// <summary>The %MW words (Modbus holding registers) seen as bytes: byte 2n is the low byte of %MWn.</summary>
public sealed class WordAreaByteSpace(ModbusDataArea area) : ByteSpace
{
    public override string Name => "%MW";
    public override int Length => ModbusLimits.AddressSpace * 2;

    public override byte Get(int index)
    {
        ushort w = area.GetUnsafe(index >> 1);
        return (index & 1) == 0 ? (byte)w : (byte)(w >> 8);
    }

    public override void Set(int index, byte value)
    {
        int i = index >> 1;
        ushort w = area.GetUnsafe(i);
        w = (index & 1) == 0 ? (ushort)((w & 0xFF00) | value) : (ushort)((w & 0x00FF) | (value << 8));
        area.SetUnsafe(i, w);
    }
}

public sealed class ArrayBitSpace(string name, int size) : BitSpace
{
    private readonly bool[] _bits = new bool[size];
    public override string Name => name;
    public override int Length => _bits.Length;
    public override bool Get(int index) => _bits[index];
    public override void Set(int index, bool value) => _bits[index] = value;
    public void Clear() => Array.Clear(_bits);
}

/// <summary>The %M bits (Modbus coils).</summary>
public sealed class CoilBitSpace(ModbusDataArea area) : BitSpace
{
    public override string Name => "%M";
    public override int Length => ModbusLimits.AddressSpace;
    public override bool Get(int index) => area.GetUnsafe(index) != 0;
    public override void Set(int index, bool value) => area.SetUnsafe(index, value ? (ushort)1 : (ushort)0);
}

/// <summary>Where a value lives. In a <see cref="ByteSpace"/>, <see cref="Bit"/> >= 0 selects one bit of the byte at <see cref="Addr"/>.</summary>
public readonly record struct Loc(Space Space, int Addr, int Bit = -1)
{
    public Loc Offset(int bytes) => this with { Addr = Addr + bytes };
}

public enum VK : byte { Bool, Int, Real, Str }

/// <summary>A value while the program computes: a boolean, a 64-bit integer, a double or a string.</summary>
public readonly struct Val
{
    public readonly VK K;
    public readonly long I;
    public readonly double R;
    public readonly string? S;

    private Val(VK k, long i, double r, string? s) { K = k; I = i; R = r; S = s; }

    public static Val B(bool b) => new(VK.Bool, b ? 1 : 0, 0, null);
    public static Val Int(long i) => new(VK.Int, i, 0, null);
    public static Val Real(double r) => new(VK.Real, 0, r, null);
    public static Val Str(string s) => new(VK.Str, 0, 0, s);

    public static readonly Val False = B(false);
    public static readonly Val True = B(true);
    public static readonly Val Zero = Int(0);

    public bool AsBool => K switch { VK.Real => R != 0, VK.Str => !string.IsNullOrEmpty(S), _ => I != 0 };
    public long AsLong => K switch { VK.Real => double.IsFinite(R) ? (long)Math.Clamp(R, long.MinValue, long.MaxValue) : 0, VK.Str => long.TryParse(S, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0, _ => I };
    public double AsDouble => K switch { VK.Real => R, VK.Str => double.TryParse(S, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0, _ => I };
    public string AsString => K switch
    {
        VK.Str => S ?? string.Empty,
        VK.Bool => I != 0 ? "TRUE" : "FALSE",
        VK.Real => R.ToString("R", CultureInfo.InvariantCulture),
        _ => I.ToString(CultureInfo.InvariantCulture),
    };

    public override string ToString() => AsString;
}

/// <summary>Typed reads and writes of elementary values.</summary>
public static class Mem
{
    public static Val Read(Loc loc, ElementaryType t)
    {
        if (loc.Space is BitSpace bits) return Val.B(bits.Get(loc.Addr));
        var s = (ByteSpace)loc.Space;
        if (loc.Bit >= 0) return Val.B(((s.Get(loc.Addr) >> loc.Bit) & 1) != 0);
        int a = loc.Addr;
        switch (t.Kind)
        {
            case ElemKind.Bool:
            case ElemKind.EBool: return Val.B((s.Get(a) & 1) != 0);
            case ElemKind.String:
            {
                var sb = new StringBuilder();
                for (int i = 0; i < t.StringLength; i++)
                {
                    byte b = s.Get(a + i);
                    if (b == 0) break;
                    sb.Append((char)b);
                }
                return Val.Str(sb.ToString());
            }
        }
        Span<byte> buf = stackalloc byte[8];
        int n = t.Size;
        for (int i = 0; i < n; i++) buf[i] = s.Get(a + i);
        return FromBytes(buf[..n], t);
    }

    public static Val FromBytes(ReadOnlySpan<byte> buf, ElementaryType t) => t.Kind switch
    {
        ElemKind.Bool or ElemKind.EBool => Val.B((buf[0] & 1) != 0),
        ElemKind.SInt => Val.Int((sbyte)buf[0]),
        ElemKind.Byte or ElemKind.USInt => Val.Int(buf[0]),
        ElemKind.Int => Val.Int(BinaryPrimitives.ReadInt16LittleEndian(buf)),
        ElemKind.Word or ElemKind.UInt => Val.Int(BinaryPrimitives.ReadUInt16LittleEndian(buf)),
        ElemKind.DInt or ElemKind.Time => Val.Int(BinaryPrimitives.ReadInt32LittleEndian(buf)),
        ElemKind.DWord or ElemKind.UDInt or ElemKind.Date or ElemKind.Tod => Val.Int(BinaryPrimitives.ReadUInt32LittleEndian(buf)),
        ElemKind.Real => Val.Real(BinaryPrimitives.ReadSingleLittleEndian(buf)),
        ElemKind.LReal => Val.Real(BinaryPrimitives.ReadDoubleLittleEndian(buf)),
        ElemKind.String => Val.Str(Encoding.Latin1.GetString(buf).TrimEnd('\0')),
        _ => Val.Int(BinaryPrimitives.ReadInt64LittleEndian(buf)),
    };

    public static void Write(Loc loc, ElementaryType t, Val v)
    {
        if (loc.Space is BitSpace bits)
        {
            bits.Set(loc.Addr, v.AsBool);
            return;
        }
        var s = (ByteSpace)loc.Space;
        if (loc.Bit >= 0)
        {
            byte cur = s.Get(loc.Addr);
            byte mask = (byte)(1 << loc.Bit);
            s.Set(loc.Addr, v.AsBool ? (byte)(cur | mask) : (byte)(cur & ~mask));
            return;
        }
        if (t.Kind == ElemKind.String)
        {
            var text = v.AsString;
            for (int i = 0; i < t.StringLength; i++)
                s.Set(loc.Addr + i, i < text.Length ? (byte)Math.Min((int)text[i], 255) : (byte)0);
            return;
        }
        Span<byte> buf = stackalloc byte[8];
        ToBytes(buf, t, v);
        for (int i = 0; i < t.Size; i++) s.Set(loc.Addr + i, buf[i]);
    }

    public static void ToBytes(Span<byte> buf, ElementaryType t, Val v)
    {
        switch (t.Kind)
        {
            case ElemKind.Bool:
            case ElemKind.EBool: buf[0] = v.AsBool ? (byte)1 : (byte)0; break;
            case ElemKind.SInt:
            case ElemKind.Byte:
            case ElemKind.USInt: buf[0] = unchecked((byte)ToInteger(v)); break;
            case ElemKind.Int:
            case ElemKind.Word:
            case ElemKind.UInt: BinaryPrimitives.WriteUInt16LittleEndian(buf, unchecked((ushort)ToInteger(v))); break;
            case ElemKind.DInt:
            case ElemKind.Time:
            case ElemKind.DWord:
            case ElemKind.UDInt:
            case ElemKind.Date:
            case ElemKind.Tod: BinaryPrimitives.WriteUInt32LittleEndian(buf, unchecked((uint)ToInteger(v))); break;
            case ElemKind.Real: BinaryPrimitives.WriteSingleLittleEndian(buf, (float)v.AsDouble); break;
            case ElemKind.LReal: BinaryPrimitives.WriteDoubleLittleEndian(buf, v.AsDouble); break;
            default: BinaryPrimitives.WriteInt64LittleEndian(buf, ToInteger(v)); break;
        }
    }

    /// <summary>An integer from any value; reals are rounded half away from zero, as REAL_TO_INT does.</summary>
    public static long ToInteger(Val v) => v.K == VK.Real
        ? (double.IsFinite(v.R) ? (long)Math.Clamp(Math.Round(v.R, MidpointRounding.AwayFromZero), long.MinValue, long.MaxValue) : 0)
        : v.AsLong;

    /// <summary>Converts a value to what a variable of type <paramref name="t"/> holds (wrapping integers to the type's width).</summary>
    public static Val Coerce(Val v, ElementaryType t)
    {
        if (t.IsBit) return Val.B(v.AsBool);
        if (t.IsReal) return t.Kind == ElemKind.Real ? Val.Real((float)v.AsDouble) : Val.Real(v.AsDouble);
        if (t.IsString) return Val.Str(v.AsString);
        return Val.Int(Wrap(ToInteger(v), t));
    }

    public static long Wrap(long value, ElementaryType t) => t.Kind switch
    {
        ElemKind.SInt => unchecked((sbyte)value),
        ElemKind.Byte or ElemKind.USInt => unchecked((byte)value),
        ElemKind.Int => unchecked((short)value),
        ElemKind.Word or ElemKind.UInt => unchecked((ushort)value),
        ElemKind.DInt or ElemKind.Time => unchecked((int)value),
        ElemKind.DWord or ElemKind.UDInt or ElemKind.Date or ElemKind.Tod => unchecked((uint)value),
        _ => value,
    };

    /// <summary>Copies <paramref name="size"/> bytes (or bits, in bit memory) from one location to another.</summary>
    public static void Copy(Loc from, Loc to, PlcType type)
    {
        if (type is ElementaryType et)
        {
            Write(to, et, Read(from, et));
            return;
        }
        if (from.Space is BitSpace || to.Space is BitSpace)
        {
            // Arrays of bits in bit memory: element by element.
            if (type is ArrayType at && at.Element is ElementaryType bit && bit.IsBit)
            {
                for (int i = 0; i < at.Count; i++)
                    Write(Element(to, at, i), bit, Read(Element(from, at, i), bit));
            }
            return;
        }
        var fs = (ByteSpace)from.Space;
        var ts = (ByteSpace)to.Space;
        int n = type.Size;
        if (ReferenceEquals(fs, ts) && to.Addr > from.Addr)
            for (int i = n - 1; i >= 0; i--) ts.Set(to.Addr + i, fs.Get(from.Addr + i));
        else
            for (int i = 0; i < n; i++) ts.Set(to.Addr + i, fs.Get(from.Addr + i));
    }

    /// <summary>The location of element <paramref name="index"/> (0-based) of an array.</summary>
    public static Loc Element(Loc array, ArrayType t, int index) =>
        array.Space is BitSpace ? array with { Addr = array.Addr + index } : array with { Addr = array.Addr + index * t.Stride };

    public static void Clear(Loc loc, PlcType type)
    {
        if (loc.Space is BitSpace bits)
        {
            int n = type is ArrayType at ? at.Count : 1;
            for (int i = 0; i < n; i++) bits.Set(loc.Addr + i, false);
            return;
        }
        var s = (ByteSpace)loc.Space;
        if (loc.Bit >= 0) { Write(loc, ElementaryType.Of(ElemKind.Bool), Val.False); return; }
        for (int i = 0; i < type.Size; i++) s.Set(loc.Addr + i, 0);
    }
}
