using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

internal static class ProcessorResults
{
    /// <summary>Stores a result object in vars under a name, so later steps can read vars.&lt;name&gt;.</summary>
    public static ScriptObject Save(ProcessorContext context, string? saveAs, ScriptObject value)
    {
        var name = string.IsNullOrWhiteSpace(saveAs) ? null : saveAs.Trim();
        if (name is not null)
        {
            context.Variables[name] = value;
        }

        return value;
    }

    /// <summary>Stores a list in vars under a name, so later steps can loop over vars.&lt;name&gt;.</summary>
    public static ScriptArray Save(ProcessorContext context, string? saveAs, ScriptArray value)
    {
        var name = string.IsNullOrWhiteSpace(saveAs) ? null : saveAs.Trim();
        if (name is not null)
        {
            context.Variables[name] = value;
        }

        return value;
    }

    public static ScriptObject Headers(IReadOnlyDictionary<string, string> headers)
    {
        var obj = new ScriptObject();
        foreach (var (name, value) in headers)
        {
            obj[name] = value;
        }

        return obj;
    }

    /// <summary>Stops the branch with a 502 describing what failed.</summary>
    public static void StopWith502(ProcessorContext context, string processor, string error)
    {
        context.Response.StatusCode = StatusCodes.Status502BadGateway;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.SetBody(ScribanRenderer.ToJson(new ScriptObject { ["error"] = $"{processor} failed", ["detail"] = error }));
        context.Stop($"{processor} failed: {error}");
    }
}
