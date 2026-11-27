namespace UnityAssetExplorer.Core.Formats.TypeTree;

public sealed partial class TypeTreeJsonReader
{
    private static int PrimitiveSize(TypeTreeNode node) => node.Type switch
    {
        "SInt8" or "UInt8" or "bool" => 1,
        "char" => node.ByteSize == 1 ? 1 : 2,
        "short" or "SInt16" or "UInt16" or "unsigned short" => 2,
        "int" or "SInt32" or "UInt32" or "unsigned int" or "Type*" or "float" => 4,
        "long long" or "SInt64" or "UInt64" or "unsigned long long" or "FileSize" or "double" => 8,
        _ => 0,
    };

    private bool TryWritePrimitive(TypeTreeNode node, string? name)
    {
        switch (node.Type)
        {
            case "SInt8": WriteValue(name, unchecked((sbyte)_cursor.ReadByte())); return true;
            case "UInt8": WriteValue(name, _cursor.ReadByte()); return true;
            case "char": WriteValue(name, node.ByteSize == 1 ? _cursor.ReadByte() : _cursor.ReadUInt16()); return true;
            case "short":
            case "SInt16": WriteValue(name, _cursor.ReadInt16()); return true;
            case "UInt16":
            case "unsigned short": WriteValue(name, _cursor.ReadUInt16()); return true;
            case "int":
            case "SInt32": WriteValue(name, _cursor.ReadInt32()); return true;
            case "UInt32":
            case "unsigned int":
            case "Type*": WriteValue(name, _cursor.ReadUInt32()); return true;
            case "long long":
            case "SInt64": WriteValue(name, _cursor.ReadInt64()); return true;
            case "UInt64":
            case "unsigned long long":
            case "FileSize": WriteValue(name, _cursor.ReadUInt64()); return true;
            case "float":
                var single = _cursor.ReadSingle();
                WriteNonFiniteAware(name, single, float.IsNaN(single) ? ".IsNaN" : ".IsInfinity");
                return true;
            case "double":
                var number = BitConverter.Int64BitsToDouble(_cursor.ReadInt64());
                WriteNonFiniteAware(name, number, double.IsNaN(number) ? ".IsNaN" : ".IsInfinity");
                return true;
            case "bool": WriteValue(name, _cursor.ReadBoolean()); return true;
            default: return false;
        }
    }

    private void WriteNonFiniteAware(string? name, float value, string suffix)
    {
        if (float.IsFinite(value))
        {
            WriteValue(name, value);
            return;
        }

        // JSON cannot represent NaN/Infinity. Keep the numeric slot as 0 and emit a sibling
        // diagnostic flag so the value is visibly lossy instead of silently rewritten.
        WriteValue(name, 0f);
        if (name is not null) _writer.WriteBoolean(UniqueName(name + suffix), true);
    }

    private void WriteNonFiniteAware(string? name, double value, string suffix)
    {
        if (double.IsFinite(value))
        {
            WriteValue(name, value);
            return;
        }

        WriteValue(name, 0d);
        if (name is not null) _writer.WriteBoolean(UniqueName(name + suffix), true);
    }

    private void WriteValue(string? name, byte value) => WriteNumber(name, value);
    private void WriteValue(string? name, sbyte value) => WriteNumber(name, value);
    private void WriteValue(string? name, short value) => WriteNumber(name, value);
    private void WriteValue(string? name, ushort value) => WriteNumber(name, value);
    private void WriteValue(string? name, int value) => WriteNumber(name, value);
    private void WriteValue(string? name, uint value) => WriteNumber(name, value);
    private void WriteValue(string? name, long value) => WriteNumber(name, value);
    private void WriteValue(string? name, ulong value) => WriteNumber(name, value);
    private void WriteValue(string? name, float value) => WriteNumber(name, value);
    private void WriteValue(string? name, double value) => WriteNumber(name, value);

    private void WriteValue(string? name, bool value)
    {
        if (name is null) _writer.WriteBooleanValue(value);
        else _writer.WriteBoolean(name, value);
    }

    private void WriteNumber(string? name, byte value) { if (name is null) _writer.WriteNumberValue(value); else _writer.WriteNumber(name, value); }
    private void WriteNumber(string? name, sbyte value) { if (name is null) _writer.WriteNumberValue(value); else _writer.WriteNumber(name, value); }
    private void WriteNumber(string? name, short value) { if (name is null) _writer.WriteNumberValue(value); else _writer.WriteNumber(name, value); }
    private void WriteNumber(string? name, ushort value) { if (name is null) _writer.WriteNumberValue(value); else _writer.WriteNumber(name, value); }
    private void WriteNumber(string? name, int value) { if (name is null) _writer.WriteNumberValue(value); else _writer.WriteNumber(name, value); }
    private void WriteNumber(string? name, uint value) { if (name is null) _writer.WriteNumberValue(value); else _writer.WriteNumber(name, value); }
    private void WriteNumber(string? name, long value) { if (name is null) _writer.WriteNumberValue(value); else _writer.WriteNumber(name, value); }
    private void WriteNumber(string? name, ulong value) { if (name is null) _writer.WriteNumberValue(value); else _writer.WriteNumber(name, value); }
    private void WriteNumber(string? name, float value) { if (name is null) _writer.WriteNumberValue(value); else _writer.WriteNumber(name, value); }
    private void WriteNumber(string? name, double value) { if (name is null) _writer.WriteNumberValue(value); else _writer.WriteNumber(name, value); }
}
