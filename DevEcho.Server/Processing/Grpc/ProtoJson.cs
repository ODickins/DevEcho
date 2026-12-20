using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Protobuf.Reflection;
using FieldType = Google.Protobuf.Reflection.FieldDescriptorProto.Type;
using FieldLabel = Google.Protobuf.Reflection.FieldDescriptorProto.Label;

namespace DevEcho.Server.Processing.Grpc;

/// <summary>
/// Converts between protobuf bytes and JSON using a parsed .proto, following the proto3 JSON mapping for the common
/// cases: lowerCamelCase names (the .proto names are accepted too), 64-bit numbers as strings, enums by name, bytes as base64,
/// maps as objects. Well-known types (Timestamp, Struct...) are treated as ordinary messages.
/// </summary>
public static class ProtoJson
{
    private const int MaxDepth = 64;

    public static JsonObject Decode(ProtoSchema schema, string messageType, ReadOnlySpan<byte> data) =>
        Decode(schema, schema.Message(messageType), data, 0);

    public static byte[] Encode(ProtoSchema schema, string messageType, JsonObject json)
    {
        var writer = new ProtoWriter();
        Encode(schema, schema.Message(messageType), json, writer, 0, messageType);
        return writer.ToArray();
    }

    public static string JsonName(FieldDescriptorProto field)
    {
        if (!string.IsNullOrEmpty(field.JsonName))
        {
            return field.JsonName;
        }

        var builder = new StringBuilder();
        var upper = false;
        foreach (var c in field.Name)
        {
            if (c == '_')
            {
                upper = true;
                continue;
            }

            builder.Append(upper ? char.ToUpperInvariant(c) : c);
            upper = false;
        }

        return builder.ToString();
    }

    private static JsonObject Decode(ProtoSchema schema, DescriptorProto message, ReadOnlySpan<byte> data, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new ProcessorException("The protobuf message nests too deeply.");
        }

        var result = new JsonObject();
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out var number, out var wireType))
        {
            var field = message.Fields.FirstOrDefault(f => f.Number == number);
            if (field is null)
            {
                reader.Skip(wireType);
                continue;
            }

            var name = JsonName(field);
            var repeated = field.label == FieldLabel.LabelRepeated;
            if (repeated && wireType == 2 && IsPackable(field.type))
            {
                var packed = new ProtoReader(reader.ReadBytes());
                var list = result[name] as JsonArray ?? new JsonArray();
                while (!packed.End)
                {
                    list.Add(ReadScalar(schema, field, ref packed, field.type is FieldType.TypeFixed64 or FieldType.TypeSfixed64 or FieldType.TypeDouble ? 1 : field.type is FieldType.TypeFixed32 or FieldType.TypeSfixed32 or FieldType.TypeFloat ? 5 : 0));
                }

                result[name] = list;
                continue;
            }

            JsonNode? value;
            if (field.type == FieldType.TypeMessage)
            {
                var nested = schema.Message(field.TypeName);
                var bytes = reader.ReadBytes();
                if (nested.Options?.MapEntry == true)
                {
                    var entry = Decode(schema, nested, bytes, depth + 1);
                    var map = result[name] as JsonObject ?? new JsonObject();
                    var key = entry["key"]?.ToString() ?? string.Empty;
                    map[key] = entry["value"]?.DeepClone();
                    result[name] = map;
                    continue;
                }

                value = Decode(schema, nested, bytes, depth + 1);
            }
            else
            {
                value = ReadScalar(schema, field, ref reader, wireType);
            }

            if (repeated)
            {
                var list = result[name] as JsonArray ?? new JsonArray();
                list.Add(value);
                result[name] = list;
            }
            else
            {
                result[name] = value;
            }
        }

        return result;
    }

    private static JsonNode? ReadScalar(ProtoSchema schema, FieldDescriptorProto field, ref ProtoReader reader, int wireType)
    {
        switch (field.type)
        {
            case FieldType.TypeDouble: return JsonValue.Create(BitConverter.Int64BitsToDouble((long)reader.ReadFixed64()));
            case FieldType.TypeFloat: return JsonValue.Create(BitConverter.Int32BitsToSingle((int)reader.ReadFixed32()));
            case FieldType.TypeInt64: return JsonValue.Create(((long)reader.ReadVarint()).ToString(CultureInfo.InvariantCulture));
            case FieldType.TypeUint64: return JsonValue.Create(reader.ReadVarint().ToString(CultureInfo.InvariantCulture));
            case FieldType.TypeInt32: return JsonValue.Create((int)reader.ReadVarint());
            case FieldType.TypeFixed64: return JsonValue.Create(reader.ReadFixed64().ToString(CultureInfo.InvariantCulture));
            case FieldType.TypeFixed32: return JsonValue.Create(reader.ReadFixed32());
            case FieldType.TypeBool: return JsonValue.Create(reader.ReadVarint() != 0);
            case FieldType.TypeString: return JsonValue.Create(Encoding.UTF8.GetString(reader.ReadBytes()));
            case FieldType.TypeBytes: return JsonValue.Create(Convert.ToBase64String(reader.ReadBytes()));
            case FieldType.TypeUint32: return JsonValue.Create((uint)reader.ReadVarint());
            case FieldType.TypeSfixed32: return JsonValue.Create((int)reader.ReadFixed32());
            case FieldType.TypeSfixed64: return JsonValue.Create(((long)reader.ReadFixed64()).ToString(CultureInfo.InvariantCulture));
            case FieldType.TypeSint32:
                var z32 = (uint)reader.ReadVarint();
                return JsonValue.Create((int)(z32 >> 1) ^ -(int)(z32 & 1));
            case FieldType.TypeSint64:
                var z64 = reader.ReadVarint();
                return JsonValue.Create(((long)(z64 >> 1) ^ -(long)(z64 & 1)).ToString(CultureInfo.InvariantCulture));
            case FieldType.TypeEnum:
                var number = (int)reader.ReadVarint();
                var name = schema.Enum(field.TypeName)?.Values.FirstOrDefault(v => v.Number == number)?.Name;
                return name is null ? JsonValue.Create(number) : JsonValue.Create(name);
            default:
                reader.Skip(wireType);
                return null;
        }
    }

    private static void Encode(ProtoSchema schema, DescriptorProto message, JsonObject json, ProtoWriter writer, int depth, string typeName)
    {
        if (depth > MaxDepth)
        {
            throw new ProcessorException("The JSON nests too deeply.");
        }

        foreach (var (key, value) in json)
        {
            if (value is null)
            {
                continue;
            }

            var field = message.Fields.FirstOrDefault(f => JsonName(f) == key || f.Name == key)
                ?? throw new ProcessorException($"{typeName.TrimStart('.')} has no field \"{key}\".");
            var path = $"{typeName.TrimStart('.')}.{key}";

            if (field.type == FieldType.TypeMessage && schema.Message(field.TypeName) is { Options.MapEntry: true } entry)
            {
                if (value is not JsonObject map)
                {
                    throw new ProcessorException($"{path} is a map; give it a JSON object.");
                }

                var keyField = entry.Fields.First(f => f.Number == 1);
                var valueField = entry.Fields.First(f => f.Number == 2);
                foreach (var (mapKey, mapValue) in map)
                {
                    var inner = new ProtoWriter();
                    WriteValue(schema, keyField, JsonValue.Create(mapKey), inner, depth + 1, path);
                    if (mapValue is not null)
                    {
                        WriteValue(schema, valueField, mapValue, inner, depth + 1, path);
                    }

                    writer.WriteTag(field.Number, 2);
                    writer.WriteBytes(inner.ToArray());
                }

                continue;
            }

            if (field.label == FieldLabel.LabelRepeated)
            {
                if (value is not JsonArray list)
                {
                    throw new ProcessorException($"{path} is repeated; give it a JSON list.");
                }

                foreach (var item in list)
                {
                    if (item is not null)
                    {
                        WriteValue(schema, field, item, writer, depth + 1, path);
                    }
                }

                continue;
            }

            WriteValue(schema, field, value, writer, depth + 1, path);
        }
    }

    private static void WriteValue(ProtoSchema schema, FieldDescriptorProto field, JsonNode value, ProtoWriter writer, int depth, string path)
    {
        try
        {
            switch (field.type)
            {
                case FieldType.TypeMessage:
                    if (value is not JsonObject obj)
                    {
                        throw new ProcessorException($"{path} is a message; give it a JSON object.");
                    }

                    var inner = new ProtoWriter();
                    Encode(schema, schema.Message(field.TypeName), obj, inner, depth, field.TypeName);
                    writer.WriteTag(field.Number, 2);
                    writer.WriteBytes(inner.ToArray());
                    break;
                case FieldType.TypeString:
                    writer.WriteTag(field.Number, 2);
                    writer.WriteBytes(Encoding.UTF8.GetBytes(Text(value)));
                    break;
                case FieldType.TypeBytes:
                    writer.WriteTag(field.Number, 2);
                    writer.WriteBytes(Convert.FromBase64String(Text(value)));
                    break;
                case FieldType.TypeBool:
                    writer.WriteTag(field.Number, 0);
                    writer.WriteVarint(Bool(value) ? 1UL : 0UL);
                    break;
                case FieldType.TypeDouble:
                    writer.WriteTag(field.Number, 1);
                    writer.WriteFixed64((ulong)BitConverter.DoubleToInt64Bits(Number(value)));
                    break;
                case FieldType.TypeFloat:
                    writer.WriteTag(field.Number, 5);
                    writer.WriteFixed32((uint)BitConverter.SingleToInt32Bits((float)Number(value)));
                    break;
                case FieldType.TypeInt32 or FieldType.TypeInt64:
                    writer.WriteTag(field.Number, 0);
                    writer.WriteVarint((ulong)Long(value));
                    break;
                case FieldType.TypeUint32 or FieldType.TypeUint64:
                    writer.WriteTag(field.Number, 0);
                    writer.WriteVarint(ULong(value));
                    break;
                case FieldType.TypeSint32 or FieldType.TypeSint64:
                    var n = Long(value);
                    writer.WriteTag(field.Number, 0);
                    writer.WriteVarint((ulong)((n << 1) ^ (n >> 63)));
                    break;
                case FieldType.TypeFixed32 or FieldType.TypeSfixed32:
                    writer.WriteTag(field.Number, 5);
                    writer.WriteFixed32((uint)Long(value));
                    break;
                case FieldType.TypeFixed64 or FieldType.TypeSfixed64:
                    writer.WriteTag(field.Number, 1);
                    writer.WriteFixed64((ulong)Long(value));
                    break;
                case FieldType.TypeEnum:
                    int number;
                    if (value is JsonValue v && v.GetValueKind() == JsonValueKind.String)
                    {
                        var name = v.GetValue<string>();
                        number = schema.Enum(field.TypeName)?.Values.FirstOrDefault(e => e.Name == name)?.Number
                            ?? (int.TryParse(name, out var parsed) ? parsed : throw new ProcessorException($"{path}: {field.TypeName.TrimStart('.')} has no value {name}."));
                    }
                    else
                    {
                        number = (int)Long(value);
                    }

                    writer.WriteTag(field.Number, 0);
                    writer.WriteVarint((ulong)(long)number);
                    break;
                default:
                    throw new ProcessorException($"{path}: groups aren't supported.");
            }
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or OverflowException)
        {
            throw new ProcessorException($"{path} can't hold {value.ToJsonString()}: {ex.Message}");
        }
    }

    private static string Text(JsonNode value) => value is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : value.ToJsonString();

    private static bool Bool(JsonNode value) => value.GetValueKind() == JsonValueKind.True || (value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() == "true");

    private static double Number(JsonNode value) =>
        double.Parse(value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);

    private static long Long(JsonNode value) =>
        (long)decimal.Parse(value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);

    private static ulong ULong(JsonNode value) =>
        (ulong)decimal.Parse(value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);

    private static bool IsPackable(FieldType type) => type is not (FieldType.TypeString or FieldType.TypeBytes or FieldType.TypeMessage or FieldType.TypeGroup);

    private ref struct ProtoReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;

        public readonly bool End => _position >= _data.Length;

        public bool TryReadTag(out int number, out int wireType)
        {
            if (End)
            {
                number = wireType = 0;
                return false;
            }

            var tag = ReadVarint();
            number = (int)(tag >> 3);
            wireType = (int)(tag & 7);
            return true;
        }

        public ulong ReadVarint()
        {
            ulong result = 0;
            for (var shift = 0; shift < 64; shift += 7)
            {
                if (End)
                {
                    throw new ProcessorException("The protobuf message is cut short.");
                }

                var b = _data[_position++];
                result |= (ulong)(b & 0x7f) << shift;
                if ((b & 0x80) == 0)
                {
                    return result;
                }
            }

            throw new ProcessorException("The protobuf message has a broken number.");
        }

        public uint ReadFixed32()
        {
            var value = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
            return value;
        }

        public ulong ReadFixed64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));

        public ReadOnlySpan<byte> ReadBytes() => Take(checked((int)ReadVarint()));

        public void Skip(int wireType)
        {
            switch (wireType)
            {
                case 0: ReadVarint(); break;
                case 1: Take(8); break;
                case 2: ReadBytes(); break;
                case 5: Take(4); break;
                default: throw new ProcessorException($"The protobuf message uses wire type {wireType}, which we don't read.");
            }
        }

        private ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || _position + count > _data.Length)
            {
                throw new ProcessorException("The protobuf message is cut short.");
            }

            var slice = _data.Slice(_position, count);
            _position += count;
            return slice;
        }
    }

    private sealed class ProtoWriter
    {
        private readonly MemoryStream _stream = new();

        public void WriteTag(int number, int wireType) => WriteVarint(((ulong)number << 3) | (uint)wireType);

        public void WriteVarint(ulong value)
        {
            while (value >= 0x80)
            {
                _stream.WriteByte((byte)(value | 0x80));
                value >>= 7;
            }

            _stream.WriteByte((byte)value);
        }

        public void WriteFixed32(uint value)
        {
            Span<byte> buffer = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
            _stream.Write(buffer);
        }

        public void WriteFixed64(ulong value)
        {
            Span<byte> buffer = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(buffer, value);
            _stream.Write(buffer);
        }

        public void WriteBytes(ReadOnlySpan<byte> bytes)
        {
            WriteVarint((ulong)bytes.Length);
            _stream.Write(bytes);
        }

        public byte[] ToArray() => _stream.ToArray();
    }
}
