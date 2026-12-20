using System.Buffers.Binary;

namespace ProtoSim.Protocols.ModbusTcp;

/// <summary>Produces one-line, human readable descriptions of Modbus TCP frames for the traffic log.</summary>
public static class ModbusFrameFormatter
{
    public static string Describe(ReadOnlySpan<byte> adu, bool isRequest)
    {
        if (adu.Length < 8) return "Incomplete frame";
        ushort tid = BinaryPrimitives.ReadUInt16BigEndian(adu);
        byte unit = adu[6];
        var pdu = adu[7..];
        string head = $"TID {tid} · Unit {unit} · ";
        try
        {
            return head + DescribePdu(pdu, isRequest);
        }
        catch (Exception)
        {
            return head + ModbusNames.Describe(pdu[0]) + " (malformed)";
        }
    }

    public static string DescribePdu(ReadOnlySpan<byte> pdu, bool isRequest)
    {
        byte fc = pdu[0];
        if ((fc & 0x80) != 0)
        {
            var code = (ModbusExceptionCode)pdu[1];
            return $"EXCEPTION {ModbusNames.Describe((byte)(fc & 0x7F))}: {(byte)code:X2} {ModbusNames.Describe(code)}";
        }

        string name = ModbusNames.Describe(fc);

        switch ((ModbusFunctionCode)fc)
        {
            case ModbusFunctionCode.ReadCoils:
            case ModbusFunctionCode.ReadDiscreteInputs:
                return isRequest ? $"{name} addr {R(pdu, 1)} qty {R(pdu, 3)}" : $"{name} → {pdu[1]} bytes";

            case ModbusFunctionCode.ReadHoldingRegisters:
            case ModbusFunctionCode.ReadInputRegisters:
            case ModbusFunctionCode.ReadWriteMultipleRegisters when !isRequest:
                if (isRequest) return $"{name} addr {R(pdu, 1)} qty {R(pdu, 3)}";
                return $"{name} → {RegisterPreview(pdu[2..(2 + pdu[1])])}";

            case ModbusFunctionCode.ReadWriteMultipleRegisters:
                return $"{name} read {R(pdu, 1)}×{R(pdu, 3)} write {R(pdu, 5)}×{R(pdu, 7)}";

            case ModbusFunctionCode.WriteSingleCoil:
                return $"{name} addr {R(pdu, 1)} = {(R(pdu, 3) == 0xFF00 ? "ON" : R(pdu, 3) == 0 ? "OFF" : $"0x{R(pdu, 3):X4}")}";

            case ModbusFunctionCode.WriteSingleRegister:
                return $"{name} addr {R(pdu, 1)} = {R(pdu, 3)}";

            case ModbusFunctionCode.WriteMultipleCoils:
            case ModbusFunctionCode.WriteMultipleRegisters:
                return $"{name} addr {R(pdu, 1)} qty {R(pdu, 3)}";

            case ModbusFunctionCode.MaskWriteRegister:
                return $"{name} addr {R(pdu, 1)} AND 0x{R(pdu, 3):X4} OR 0x{R(pdu, 5):X4}";

            case ModbusFunctionCode.Diagnostics:
                return $"{name} sub-function 0x{R(pdu, 1):X4}";

            case ModbusFunctionCode.EncapsulatedInterface:
                return isRequest
                    ? $"{name} code {pdu[2]} object {pdu[3]}"
                    : $"{name} code {pdu[2]} · {pdu[6]} objects{(pdu[4] == 0xFF ? " (more follow)" : "")}";

            default:
                if (fc == UmasFunctionCode && pdu.Length >= 3)
                {
                    if (isRequest) return $"UMAS {UmasName(pdu[2])} ({pdu.Length} bytes)";
                    return pdu[2] == 0xFE ? $"UMAS OK ({pdu.Length} bytes)" : pdu[2] == 0xFD ? "UMAS refused" : $"UMAS ({pdu.Length} bytes)";
                }
                return $"{name} ({pdu.Length} bytes)";
        }
    }

    /// <summary>Schneider's UMAS protocol travels in Modbus function code 90.</summary>
    public const byte UmasFunctionCode = 0x5A;

    public static string UmasName(byte code) => code switch
    {
        0x01 => "Init communication",
        0x02 => "Read PLC ID",
        0x03 => "Read project info",
        0x04 => "Read PLC status",
        0x06 => "Read card info",
        0x0A => "Repeat",
        0x10 => "Take reservation",
        0x11 => "Release reservation",
        0x12 => "Keep alive",
        0x20 => "Read memory block",
        0x22 => "Read variables",
        0x23 => "Write variables",
        0x24 => "Read coils/registers",
        0x25 => "Write coils/registers",
        0x26 => "Read data dictionary",
        0x30 => "Initialize upload",
        0x31 => "Upload block",
        0x32 => "End upload",
        0x33 => "Initialize download",
        0x34 => "Download block",
        0x35 => "End download",
        0x40 => "Start PLC",
        0x41 => "Stop PLC",
        0x50 => "Monitor PLC",
        0x58 => "Check PLC",
        0x70 => "Read I/O object",
        0x71 => "Write I/O object",
        0x73 => "Get module status",
        _ => $"function 0x{code:X2}",
    };

    private static ushort R(ReadOnlySpan<byte> p, int offset) => BinaryPrimitives.ReadUInt16BigEndian(p[offset..]);

    private static string RegisterPreview(ReadOnlySpan<byte> data)
    {
        int n = data.Length / 2;
        const int max = 8;
        var values = new List<string>(Math.Min(n, max));
        for (int i = 0; i < Math.Min(n, max); i++)
            values.Add(BinaryPrimitives.ReadUInt16BigEndian(data[(i * 2)..]).ToString());
        return $"[{string.Join(", ", values)}{(n > max ? $", … +{n - max}" : "")}]";
    }
}
