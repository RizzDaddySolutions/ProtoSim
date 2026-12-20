using System.Globalization;

namespace ProtoSim.Protocols.Modicon.Plc;

/// <summary>The elementary data types of Control Expert (IEC 61131-3 plus EBOOL).</summary>
public enum ElemKind
{
    Bool,
    EBool,
    Byte,
    Word,
    DWord,
    LWord,
    SInt,
    Int,
    DInt,
    LInt,
    USInt,
    UInt,
    UDInt,
    ULInt,
    Real,
    LReal,
    Time,
    Date,
    Tod,
    Dt,
    String,
}

/// <summary>A data type: elementary, array, structure (DDT) or function block (DFB / EFB).</summary>
public abstract class PlcType
{
    public abstract string Name { get; }

    /// <summary>Size in bytes in byte-addressed memory.</summary>
    public abstract int Size { get; }

    /// <summary>Alignment in bytes in byte-addressed memory (M580 aligns 32-bit values on 4 bytes).</summary>
    public abstract int Align { get; }

    public override string ToString() => Name;
}

public sealed class ElementaryType : PlcType
{
    private static readonly Dictionary<ElemKind, ElementaryType> Cache = [];

    private ElementaryType(ElemKind kind, int stringLength)
    {
        Kind = kind;
        StringLength = stringLength;
    }

    public ElemKind Kind { get; }

    /// <summary>For STRING: the number of characters (Control Expert's default is 16).</summary>
    public int StringLength { get; }

    public static ElementaryType Of(ElemKind kind)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue(kind, out var t)) Cache[kind] = t = new ElementaryType(kind, kind == ElemKind.String ? 16 : 0);
            return t;
        }
    }

    public static ElementaryType String(int length) => length == 16 ? Of(ElemKind.String) : new ElementaryType(ElemKind.String, Math.Clamp(length, 1, 65534));

    public override string Name => Kind == ElemKind.String
        ? (StringLength == 16 ? "STRING" : $"STRING[{StringLength}]")
        : Kind.ToString().ToUpperInvariant() switch { "TOD" => "TOD", "DT" => "DT", var s => s };

    public override int Size => Kind switch
    {
        ElemKind.Bool or ElemKind.EBool or ElemKind.Byte or ElemKind.SInt or ElemKind.USInt => 1,
        ElemKind.Word or ElemKind.Int or ElemKind.UInt => 2,
        ElemKind.DWord or ElemKind.DInt or ElemKind.UDInt or ElemKind.Real or ElemKind.Time or ElemKind.Date or ElemKind.Tod => 4,
        ElemKind.String => StringLength,
        _ => 8,
    };

    public override int Align => Kind == ElemKind.String ? 1 : Size;

    public bool IsBit => Kind is ElemKind.Bool or ElemKind.EBool;
    public bool IsReal => Kind is ElemKind.Real or ElemKind.LReal;
    public bool IsString => Kind == ElemKind.String;
    public bool IsInteger => !IsBit && !IsReal && !IsString;

    public bool IsSigned => Kind is ElemKind.SInt or ElemKind.Int or ElemKind.DInt or ElemKind.LInt or ElemKind.Time;

    /// <summary>Bits of an integer type (also for TIME, DATE, TOD and DT, which are stored as numbers).</summary>
    public int Bits => IsBit ? 1 : Size * 8;

    private static readonly Dictionary<string, ElemKind> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BOOL"] = ElemKind.Bool, ["EBOOL"] = ElemKind.EBool, ["BYTE"] = ElemKind.Byte, ["WORD"] = ElemKind.Word,
        ["DWORD"] = ElemKind.DWord, ["LWORD"] = ElemKind.LWord, ["SINT"] = ElemKind.SInt, ["INT"] = ElemKind.Int,
        ["DINT"] = ElemKind.DInt, ["LINT"] = ElemKind.LInt, ["USINT"] = ElemKind.USInt, ["UINT"] = ElemKind.UInt,
        ["UDINT"] = ElemKind.UDInt, ["ULINT"] = ElemKind.ULInt, ["REAL"] = ElemKind.Real, ["LREAL"] = ElemKind.LReal,
        ["TIME"] = ElemKind.Time, ["DATE"] = ElemKind.Date, ["TOD"] = ElemKind.Tod, ["TIME_OF_DAY"] = ElemKind.Tod,
        ["DT"] = ElemKind.Dt, ["DATE_AND_TIME"] = ElemKind.Dt, ["STRING"] = ElemKind.String,
    };

    public static bool TryParse(string name, out ElementaryType type)
    {
        type = null!;
        var n = name.Trim();
        if (n.StartsWith("STRING", StringComparison.OrdinalIgnoreCase) && n.Length > 6)
        {
            var rest = n[6..].Trim();
            if (rest.StartsWith('[') && rest.EndsWith(']') &&
                int.TryParse(rest[1..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int len))
            {
                type = String(len);
                return true;
            }
            return false;
        }
        if (!Names.TryGetValue(n, out var kind)) return false;
        type = Of(kind);
        return true;
    }

    public static bool IsName(string name) => Names.ContainsKey(name.Trim());
}

public sealed class ArrayType(PlcType element, int low, int high, string? name = null) : PlcType
{
    public PlcType Element { get; } = element;
    public int Low { get; } = low;
    public int High { get; } = high;
    public int Count => High - Low + 1;

    /// <summary>Distance between elements in byte memory.</summary>
    public int Stride => AlignUp(Element.Size, Element.Align);

    public override string Name => name ?? $"ARRAY[{Low}..{High}] OF {Element.Name}";
    public override int Size => Stride * Count;
    public override int Align => Element.Align;

    internal static int AlignUp(int value, int align) => align <= 1 ? value : (value + align - 1) / align * align;
}

public sealed class PlcField(string name, PlcType type, int offset, string comment = "", string? initialValue = null)
{
    public string Name { get; } = name;
    public PlcType Type { get; } = type;
    public int Offset { get; } = offset;
    public string Comment { get; } = comment;
    public string? InitialValue { get; } = initialValue;
}

/// <summary>A structure: a DDT, or the instance data of a function block.</summary>
public class StructType : PlcType
{
    private readonly List<PlcField> _fields = [];
    private readonly Dictionary<string, PlcField> _byName = new(StringComparer.OrdinalIgnoreCase);
    private int _size;
    private int _align = 1;

    public StructType(string name) => StructName = name;

    public string StructName { get; }
    public override string Name => StructName;
    public IReadOnlyList<PlcField> Fields => _fields;
    public override int Size => ArrayType.AlignUp(_size, _align);
    public override int Align => _align;

    public PlcField AddField(string name, PlcType type, string comment = "", string? initialValue = null)
    {
        int offset = ArrayType.AlignUp(_size, type.Align);
        var f = new PlcField(name, type, offset, comment, initialValue);
        _fields.Add(f);
        _byName[name] = f;
        _size = offset + type.Size;
        _align = Math.Max(_align, Math.Min(type.Align, 8));
        return f;
    }

    public PlcField? Field(string name) => _byName.GetValueOrDefault(name);
}

public enum FbParameterKind { Input, Output, InOut, Public, Private }

/// <summary>A function block type: a DFB written in the project, or a standard EFB implemented natively.</summary>
public sealed class FbType(string name) : StructType(name)
{
    private readonly Dictionary<string, FbParameterKind> _kinds = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Inputs { get; } = [];
    public List<string> Outputs { get; } = [];
    public List<string> InOuts { get; } = [];

    /// <summary>The body of a DFB, once compiled.</summary>
    internal List<Statement>? Body { get; set; }

    /// <summary>Errors found compiling the DFB body (it then does nothing when called).</summary>
    internal string? BodyError { get; set; }

    /// <summary>The source of a DFB body, as imported.</summary>
    public List<(string Name, string Language, string Source)> Sections { get; } = [];

    /// <summary>A standard block implemented in C#.</summary>
    internal Action<FbCall>? Native { get; set; }

    public PlcField AddParameter(string name, PlcType type, FbParameterKind kind, string comment = "", string? init = null)
    {
        _kinds[name] = kind;
        switch (kind)
        {
            case FbParameterKind.Input: Inputs.Add(name); break;
            case FbParameterKind.Output: Outputs.Add(name); break;
            case FbParameterKind.InOut: InOuts.Add(name); break;
        }
        return AddField(name, type, comment, init);
    }

    public FbParameterKind KindOf(string name) => _kinds.GetValueOrDefault(name, FbParameterKind.Private);

    /// <summary>True for members a client may see from outside (inputs, outputs and public variables).</summary>
    public bool IsVisible(string name) => KindOf(name) is FbParameterKind.Input or FbParameterKind.Output or FbParameterKind.Public;
}
