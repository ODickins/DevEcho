using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Xml;

namespace DevEcho.Server.OpenApi;

/// <summary>How an answer compares with a spec.</summary>
/// <param name="Operation">The operation it was held against, e.g. "GET /pets/{petId}"; null when the spec has none.</param>
/// <param name="Problems">What doesn't match; empty when it all does.</param>
/// <param name="Remarks">What we left unchecked, and why.</param>
internal sealed record AnswerCheckResult(string? Operation, IReadOnlyList<string> Problems, IReadOnlyList<string> Remarks);

/// <summary>Holds an answer against a spec: its status, headers, content type and body.</summary>
internal static class AnswerCheck
{
    /// <summary>Longest body we check, after decompressing.</summary>
    public const int MaxBodyBytes = 2 * 1024 * 1024;

    public static AnswerCheckResult Run(OpenApiContract contract, string method, string path, string? prefix, ResponseData response)
    {
        if (contract.Find(method, path, prefix, out var problem) is not { } operation)
        {
            return new AnswerCheckResult(null, [problem], []);
        }

        if (contract.Response(operation, response.StatusCode) is not { } expected)
        {
            return new AnswerCheckResult(operation.Name, [$"The spec has no {response.StatusCode} answer for {operation.Name}."], []);
        }

        var problems = new List<string>();
        var remarks = new List<string>();
        CheckHeaders(contract, expected, response, problems);
        CheckBody(contract, expected, method, response, problems, remarks);
        return new AnswerCheckResult(operation.Name, [.. problems.Take(ContractSchema.MaxProblems)], remarks);
    }

    private static void CheckHeaders(OpenApiContract contract, JsonObject expected, ResponseData response, List<string> problems)
    {
        foreach (var (name, node) in expected["headers"] as JsonObject ?? [])
        {
            // The spec's content says what this one should be, and OpenAPI ignores it here.
            if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) || contract.Resolve(node) is not JsonObject header)
            {
                continue;
            }

            string? value = name.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase) && response.Cookies.Count > 0
                ? response.Cookies[0]
                : response.Headers.GetValueOrDefault(name);
            if (string.IsNullOrEmpty(value))
            {
                if (OpenApiContract.IsTrue(header["required"]))
                {
                    problems.Add($"Header {name} is missing.");
                }

                continue;
            }

            if (header["schema"] is { } schema && AsJson(contract, schema, value) is { } json)
            {
                problems.AddRange(contract.Schema(schema, forResponse: true).Check(json, $"header {name}"));
            }
        }
    }

    /// <summary>A header is text, so whether "5" is a number depends on what the spec wants. Null for lists and objects, which have several notations.</summary>
    private static string? AsJson(OpenApiContract contract, JsonNode schema, string value)
    {
        var node = (contract.Resolve(schema) as JsonObject)?["type"];
        var types = (node is JsonArray several ? several.Select(OpenApiContract.Text) : [OpenApiContract.Text(node)]).OfType<string>().ToHashSet();
        if (types.Overlaps(["array", "object"]))
        {
            return null;
        }

        var isNumber = types.Overlaps(["integer", "number"])
            && decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _);
        return isNumber ? decimal.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)
            : types.Contains("boolean") && value is "true" or "false" ? value
            : JsonSerializer.Serialize(value);
    }

    private static void CheckBody(OpenApiContract contract, JsonObject expected, string method, ResponseData response, List<string> problems, List<string> remarks)
    {
        // These never carry a body, whatever the steps wrote. Without content the spec says nothing about one.
        if (HttpMethods.IsHead(method) || response.StatusCode is 204 or 205 or 304 || expected["content"] is not JsonObject { Count: > 0 } content)
        {
            return;
        }

        var body = response.GetBodyBytes();
        if (body.Length == 0)
        {
            problems.Add($"The body is empty. The spec has {string.Join(" or ", content.Select(c => c.Key).Take(3))}.");
            return;
        }

        var type = MediaType(response.ContentType ?? response.Headers.GetValueOrDefault("Content-Type"));
        if (type.Length == 0)
        {
            problems.Add("The answer has no content type.");
            return;
        }

        // The most exact one that fits: application/json, then application/*, then */*.
        var match = content.Where(c => Fits(MediaType(c.Key), type)).OrderBy(c => c.Key.Count(k => k == '*')).Select(c => (KeyValuePair<string, JsonNode?>?)c).FirstOrDefault();
        if (match is not { } media)
        {
            problems.Add($"The content type is {type}. The spec has {string.Join(" or ", content.Select(c => c.Key).Take(3))}.");
            return;
        }

        var isJson = type is "application/json" or "text/json" || type.EndsWith("+json", StringComparison.Ordinal);
        var isXml = type is "application/xml" or "text/xml" || type.EndsWith("+xml", StringComparison.Ordinal);
        if (!isJson && !isXml)
        {
            remarks.Add($"we don't look inside {type}");
            return;
        }

        if (Decode(body, response.Headers.GetValueOrDefault("Content-Encoding"), remarks) is not { } text)
        {
            return;
        }

        if (isXml)
        {
            try
            {
                XmlTools.Parse(text);
                remarks.Add("for XML we only check that it is well-formed");
            }
            catch (XmlException ex)
            {
                problems.Add($"The body is not valid XML: {ex.Message}");
            }

            return;
        }

        if ((contract.Resolve(media.Value) as JsonObject)?["schema"] is { } schema)
        {
            var compiled = contract.Schema(schema, forResponse: true);
            problems.AddRange(compiled.Check(text, "body"));
            if (compiled.Unresolved.Count > 0)
            {
                remarks.Add($"not checked: {string.Join(", ", compiled.Unresolved.Take(3))}");
            }
        }
        else if (contract.Schema(OpenApiContract.Anything, forResponse: true).Check(text, "body") is { Count: > 0 } invalid)
        {
            problems.AddRange(invalid);
        }
    }

    private static bool Fits(string pattern, string type) =>
        pattern == type || pattern is "*/*" or "*"
        || pattern.EndsWith("/*", StringComparison.Ordinal) && type.StartsWith(pattern[..^1], StringComparison.Ordinal);

    private static string MediaType(string? contentType) => (contentType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();

    /// <summary>The body as text. Null, with a remark, when it's too big or packed in a way we don't know.</summary>
    private static string? Decode(byte[] body, string? encoding, List<string> remarks)
    {
        var tooBig = $"the body is over {MaxBodyBytes / 1024 / 1024} MB, so we didn't look inside";
        try
        {
            using var input = new MemoryStream(body, writable: false);
            using Stream? unpacked = encoding?.Trim().ToLowerInvariant() switch
            {
                null or "" or "identity" => input,
                "gzip" or "x-gzip" => new GZipStream(input, CompressionMode.Decompress),
                "br" => new BrotliStream(input, CompressionMode.Decompress),
                "deflate" => new ZLibStream(input, CompressionMode.Decompress),
                _ => null,
            };
            if (unpacked is null)
            {
                remarks.Add($"we can't unpack {encoding}");
                return null;
            }

            // Never unpack more than we check: a few KB can hold gigabytes.
            using var output = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = unpacked.Read(buffer)) > 0)
            {
                if (output.Length + read > MaxBodyBytes)
                {
                    remarks.Add(tooBig);
                    return null;
                }

                output.Write(buffer, 0, read);
            }

            return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length).TrimStart('\uFEFF');
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException)
        {
            remarks.Add($"the body isn't really {encoding}");
            return null;
        }
    }
}
