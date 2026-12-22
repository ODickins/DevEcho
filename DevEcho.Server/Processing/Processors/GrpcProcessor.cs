using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Calls;
using DevEcho.Server.Processing.Grpc;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class GrpcSettings
{
    public Guid? ProtoFileId { get; set; }
    public string? Method { get; set; }
    public string Response { get; set; } = "{\n  \"message\": \"Hello {{ vars.grpc.request.name }}\"\n}";
    public int Status { get; set; }
    public string? StatusMessage { get; set; }
}

/// <summary>Answers unary gRPC (and gRPC-Web) calls from an uploaded .proto: the request is decoded to JSON, the reply encoded from a JSON template.</summary>
public sealed class GrpcProcessor(ScribanRenderer renderer, FileStore files, ProtoSchemaCache schemas) : Processor<GrpcSettings>
{
    public const string TypeName = "grpc";
    private const int MaxMessageBytes = 4 * 1024 * 1024;

    public override string Type => TypeName;
    public override string Name => "gRPC";
    public override string Category => ProcessorCategories.Protocols;
    public override bool IsBodyWriter => true;
    public override string Description => "Answers unary gRPC and gRPC-Web calls from an uploaded .proto. Set the flow to POST /package.Service/Method.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        new ProcessorField("protoFileId", ".proto file", ProcessorFieldKinds.File, null,
            "Imports of Google's well-known types work; put everything else in this one file.", Required: true),
        Field.Text("method", "Method", "", "package.Service/Method. Empty: taken from the request path, which is how gRPC calls arrive."),
        Field.Template("response", "Reply (JSON)", "{\n  \"message\": \"Hello {{ vars.grpc.request.name }}\"\n}",
            "Scriban that renders the reply message as JSON (proto3 JSON names). The request is in vars.grpc.request."),
        Field.Select("status", "gRPC status", [
            "0=0 OK", "1=1 CANCELLED", "2=2 UNKNOWN", "3=3 INVALID_ARGUMENT", "4=4 DEADLINE_EXCEEDED", "5=5 NOT_FOUND", "6=6 ALREADY_EXISTS",
            "7=7 PERMISSION_DENIED", "8=8 RESOURCE_EXHAUSTED", "9=9 FAILED_PRECONDITION", "10=10 ABORTED", "12=12 UNIMPLEMENTED",
            "13=13 INTERNAL", "14=14 UNAVAILABLE", "16=16 UNAUTHENTICATED",
        ]),
        Field.ScribanLine("statusMessage", "Status message", "", "Scriban. Sent as grpc-message when the status isn't OK.", "status=1|2|3|4|5|6|7|8|9|10|12|13|14|16"),
    ];

    protected override async Task ExecuteAsync(ProcessorContext context, GrpcSettings settings, CancellationToken cancellationToken)
    {
        if (settings.ProtoFileId is not { } fileId || fileId == Guid.Empty)
        {
            throw new ProcessorException("Upload the .proto file for this gRPC step.");
        }

        var file = await files.GetAsync(fileId, cancellationToken) ?? throw new ProcessorException("The uploaded .proto file no longer exists. Upload it again.");
        var schema = schemas.Get(fileId, file.Data, file.FileName);
        var methodName = string.IsNullOrWhiteSpace(settings.Method) ? context.Request.Path.Trim('/') : settings.Method.Trim().Trim('/');
        var method = schema.FindMethod(methodName)
            ?? throw new ProcessorException($"The .proto has no method {methodName}. It has: {string.Join(", ", schema.Methods.Take(10))}.");
        if (method.ClientStreaming || method.ServerStreaming)
        {
            throw new ProcessorException($"{methodName} streams; this step answers unary calls only.");
        }

        var requestType = context.Request.ContentType ?? string.Empty;
        var web = requestType.StartsWith("application/grpc-web", StringComparison.OrdinalIgnoreCase);
        var webText = requestType.StartsWith("application/grpc-web-text", StringComparison.OrdinalIgnoreCase);

        JsonObject request;
        var body = context.Request.BodyBytes;
        if (webText)
        {
            body = DecodeBase64Frames(body);
        }

        var message = ReadFrame(body);
        try
        {
            request = message is null ? new JsonObject() : ProtoJson.Decode(schema, method.InputType, message);
        }
        catch (ProcessorException ex)
        {
            throw new ProcessorException($"We couldn't read the request as {method.InputType.TrimStart('.')}: {ex.Message}");
        }

        context.Variables["grpc"] = new ScriptObject
        {
            ["method"] = methodName,
            ["request"] = ScribanRenderer.FromJsonNode(request) ?? new ScriptObject(),
            ["metadata"] = ProcessorResults.Headers(context.Request.Headers.Where(h => !h.Key.StartsWith(':')).ToDictionary()),
        };

        var status = settings.Status;
        var trailers = new Dictionary<string, string> { ["grpc-status"] = status.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        if (status != 0 && !string.IsNullOrWhiteSpace(settings.StatusMessage))
        {
            trailers["grpc-message"] = Uri.EscapeDataString(renderer.Render(settings.StatusMessage, context).Trim());
        }

        byte[] payload = [];
        if (status == 0)
        {
            var text = renderer.Render(settings.Response, context);
            JsonObject reply;
            try
            {
                reply = string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text) as JsonObject
                    ?? throw new ProcessorException("The reply must render a JSON object.");
            }
            catch (JsonException ex)
            {
                throw new ProcessorException($"The reply isn't valid JSON after rendering: {ex.Message}");
            }

            payload = Frame(ProtoJson.Encode(schema, method.OutputType, reply), trailer: false);
        }

        var response = context.Response;
        response.StatusCode = 200;
        if (web)
        {
            // gRPC-Web carries the trailers as a last frame in the body.
            var trailerText = string.Concat(trailers.Select(t => $"{t.Key}:{t.Value}\r\n"));
            var all = payload.Concat(Frame(Encoding.ASCII.GetBytes(trailerText), trailer: true)).ToArray();
            response.ContentType = webText ? "application/grpc-web-text+proto" : "application/grpc-web+proto";
            response.SetBody(webText ? Encoding.ASCII.GetBytes(Convert.ToBase64String(all)) : all, response.ContentType);
        }
        else if (status != 0)
        {
            // Trailers-only: an error goes in the headers with no body.
            response.ContentType = "application/grpc";
            foreach (var (name, value) in trailers)
            {
                response.Headers[name] = value;
            }

            response.SetBody([], response.ContentType);
        }
        else
        {
            response.ContentType = "application/grpc";
            response.SetBody(payload, response.ContentType);
            foreach (var (name, value) in trailers)
            {
                response.Trailers[name] = value;
            }
        }

        context.StepNote = $"{methodName}: {(status == 0 ? $"OK, {payload.Length} bytes" : $"status {status}")}{(web ? " (gRPC-Web)" : "")}";
    }

    /// <summary>The first message of a length-prefixed gRPC body, or null for an empty body.</summary>
    private static byte[]? ReadFrame(byte[] body)
    {
        if (body.Length == 0)
        {
            return null;
        }

        if (body.Length < 5)
        {
            throw new ProcessorException("The body isn't a gRPC message (it's shorter than the 5-byte frame header).");
        }

        if (body[0] != 0)
        {
            throw new ProcessorException("The request is compressed (grpc-encoding); send it uncompressed.");
        }

        var length = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(1, 4));
        if (length > MaxMessageBytes || 5 + length > body.Length)
        {
            throw new ProcessorException("The gRPC frame says it's longer than the body.");
        }

        return body.AsSpan(5, (int)length).ToArray();
    }

    public static byte[] Frame(byte[] message, bool trailer)
    {
        var framed = new byte[5 + message.Length];
        framed[0] = trailer ? (byte)0x80 : (byte)0;
        BinaryPrimitives.WriteUInt32BigEndian(framed.AsSpan(1, 4), (uint)message.Length);
        message.CopyTo(framed, 5);
        return framed;
    }

    private static byte[] DecodeBase64Frames(byte[] body)
    {
        try
        {
            return Convert.FromBase64String(Encoding.ASCII.GetString(body).Trim());
        }
        catch (FormatException)
        {
            throw new ProcessorException("The grpc-web-text body isn't valid base64.");
        }
    }
}
