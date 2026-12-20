using System.Collections.Concurrent;
using Google.Protobuf.Reflection;
using ProtoBuf.Reflection;

namespace DevEcho.Server.Processing.Grpc;

/// <summary>A parsed .proto file: its messages, enums and service methods, looked up by full name.</summary>
public sealed class ProtoSchema
{
    private readonly Dictionary<string, DescriptorProto> _messages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EnumDescriptorProto> _enums = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Service, MethodDescriptorProto Method)> _methods = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Methods => _methods.Keys;

    /// <summary>Parses .proto text. Imports of Google's well-known types (google/protobuf/*.proto) work; other imports don't.</summary>
    public static ProtoSchema Parse(string protoText, string fileName = "upload.proto")
    {
        var set = new FileDescriptorSet();
        set.Add(fileName, true, new StringReader(protoText));
        set.Process();
        var errors = set.GetErrors().Where(e => e.IsError).ToList();
        if (errors.Count > 0)
        {
            throw new ProcessorException("The .proto file has errors: " + string.Join("; ", errors.Take(5).Select(e => $"line {e.LineNumber}: {e.Message}")));
        }

        var schema = new ProtoSchema();
        foreach (var file in set.Files)
        {
            var prefix = string.IsNullOrEmpty(file.Package) ? "." : $".{file.Package}.";
            foreach (var message in file.MessageTypes)
            {
                schema.AddMessage(prefix + message.Name, message);
            }

            foreach (var @enum in file.EnumTypes)
            {
                schema._enums[prefix + @enum.Name] = @enum;
            }

            if (!file.IncludeInOutput)
            {
                continue;
            }

            foreach (var service in file.Services)
            {
                var serviceName = (string.IsNullOrEmpty(file.Package) ? "" : file.Package + ".") + service.Name;
                foreach (var method in service.Methods)
                {
                    schema._methods[$"{serviceName}/{method.Name}"] = (serviceName, method);
                }
            }
        }

        return schema;
    }

    private void AddMessage(string fullName, DescriptorProto message)
    {
        _messages[fullName] = message;
        foreach (var nested in message.NestedTypes)
        {
            AddMessage($"{fullName}.{nested.Name}", nested);
        }

        foreach (var @enum in message.EnumTypes)
        {
            _enums[$"{fullName}.{@enum.Name}"] = @enum;
        }
    }

    public MethodDescriptorProto? FindMethod(string name) => _methods.TryGetValue(name.Trim().TrimStart('/'), out var m) ? m.Method : null;

    public DescriptorProto Message(string fullName) =>
        _messages.TryGetValue(fullName, out var m) ? m : throw new ProcessorException($"The .proto has no message {fullName.TrimStart('.')}.");

    public EnumDescriptorProto? Enum(string fullName) => _enums.GetValueOrDefault(fullName);
}

/// <summary>Parsed .proto files by uploaded file id, so each is parsed once.</summary>
public sealed class ProtoSchemaCache
{
    private readonly ConcurrentDictionary<Guid, ProtoSchema> _schemas = new();

    public ProtoSchema Get(Guid fileId, byte[] data, string fileName)
    {
        if (_schemas.TryGetValue(fileId, out var schema))
        {
            return schema;
        }

        if (_schemas.Count > 200)
        {
            _schemas.Clear();
        }

        schema = ProtoSchema.Parse(System.Text.Encoding.UTF8.GetString(data), fileName);
        _schemas[fileId] = schema;
        return schema;
    }
}
