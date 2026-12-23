using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevEcho.Server.Processing;

/// <summary>
/// A step in a flow. Implement this (or <see cref="Processor{TSettings}"/>) and register it with
/// <c>services.AddSingleton&lt;IProcessor, MyProcessor&gt;()</c>; the admin UI picks it up automatically.
/// </summary>
public interface IProcessor
{
    /// <summary>Stable identifier stored with flows, e.g. "scriban-body".</summary>
    string Type { get; }

    string Name { get; }
    string Description { get; }

    /// <summary>Group in the Add processor picker: one of <see cref="ProcessorCategories"/>.</summary>
    string Category { get; }

    /// <summary>Body writers produce the response body. A branch can have only one.</summary>
    bool IsBodyWriter => Category == ProcessorCategories.BodyWriter;

    /// <summary>
    /// Looks at the finished response: it stands at the end of the branch, and still runs when an earlier step answered
    /// and skipped the rest. It doesn't run when a step failed.
    /// </summary>
    bool RunsLast => false;

    /// <summary>Describes the settings form the admin UI shows for this processor.</summary>
    IReadOnlyList<ProcessorField> Fields { get; }

    Task ExecuteAsync(ProcessorContext context, JsonObject settings, CancellationToken cancellationToken);

    /// <summary>
    /// Where these settings send their secrets (header rows marked secret, and "secrets" rows), such as "https://api.example.com".
    /// Each is encrypted for that destination and refused for any other. Null for steps that send none.
    /// </summary>
    string? SecretDestination(JsonObject settings) => null;

    /// <summary>What the processor uses for settings that are missing, as JSON; null when unknown. Validation reads it.</summary>
    JsonObject? DefaultSettings => null;

    /// <summary>
    /// Settings the processor could not read at all (a word where a number goes, a list where text goes), as
    /// (setting path, JSON error) pairs, e.g. ("headers[0].name", "..."). Empty when they read fine.
    /// </summary>
    IReadOnlyList<(string Path, string Error)> ReadProblems(JsonObject settings) => [];
}

/// <summary>
/// One setting in the admin UI form. See <see cref="ProcessorFieldKinds"/> for the kinds.
/// </summary>
/// <param name="Options">Choices for a select (the stored values).</param>
/// <param name="VisibleWhen">Shows the field only when another field has one of these values, e.g. "auth=true" or "mode=jsonSchema|openApi".</param>
/// <param name="Columns">For rows fields: the fields of each row.</param>
/// <param name="Scriban">For text fields that are run as a Scriban template: one of <see cref="ScribanFields"/>. The UI then offers the template editor.</param>
/// <param name="CanBeSecret">For headers fields we send to other systems: a row with "secret": true is stored encrypted and never shown again.</param>
public sealed record ProcessorField(
    string Key,
    string Label,
    string Kind,
    JsonNode? Default = null,
    string? Help = null,
    IReadOnlyList<string>? Options = null,
    string? VisibleWhen = null,
    IReadOnlyList<ProcessorField>? Columns = null,
    IReadOnlyList<string>? OptionLabels = null,
    double? Min = null,
    double? Max = null,
    bool Required = false,
    string? Scriban = null,
    bool CanBeSecret = false);

/// <summary>How a text field that holds a template is edited.</summary>
public static class ScribanFields
{
    /// <summary>One line, such as a URL, a key or a subject.</summary>
    public const string Line = "line";

    /// <summary>A body or other text that can run over several lines.</summary>
    public const string Block = "block";
}

public static class ProcessorFieldKinds
{
    public const string Text = "text";

    /// <summary>Multi-line Scriban template.</summary>
    public const string Template = "template";

    /// <summary>Multi-line plain text or JSON (not a template).</summary>
    public const string Code = "code";
    /// <summary>Multi-line prose for people (a spell-checked text box), never run as a template.</summary>
    public const string LongText = "longText";
    public const string Number = "number";

    /// <summary>A single Scriban expression, written without braces (Set variables).</summary>
    public const string Expression = "expression";

    /// <summary>Name/value list; values are templates.</summary>
    public const string Headers = "headers";
    public const string Select = "select";

    /// <summary>Two-step select: pick a group, then an option in it. Options are "group.item"; labels are "Group › Item".</summary>
    public const string GroupedSelect = "groupedSelect";
    public const string Switch = "switch";

    /// <summary>Stored encrypted; the UI never shows it again.</summary>
    public const string Password = "password";

    /// <summary>An uploaded file, stored by id.</summary>
    public const string File = "file";

    /// <summary>Another flow, stored by id.</summary>
    public const string Flow = "flow";

    /// <summary>A list of rows, each with the fields in Columns.</summary>
    public const string Rows = "rows";
}

public static class ProcessorCategories
{
    public const string Setup = "setup";
    public const string BodyWriter = "body";
    public const string Calls = "calls";
    public const string Checks = "checks";
    public const string Data = "data";
    public const string Timing = "timing";

    /// <summary>Speaks a protocol other than plain HTTP/JSON: GraphQL, SOAP, WebSocket, gRPC, OAuth.</summary>
    public const string Protocols = "protocols";

    /// <summary>Adjusts the response another step wrote: cookies, compression.</summary>
    public const string Response = "response";

    /// <summary>Anything that fits no other group, such as Note.</summary>
    public const string Other = "other";
}

/// <summary>Base class that turns the stored JSON settings into a typed settings object.</summary>
public abstract class Processor<TSettings> : IProcessor where TSettings : new()
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public abstract string Type { get; }
    public abstract string Name { get; }
    public abstract string Description { get; }
    public abstract string Category { get; }

    /// <summary>Body writers produce the response body; a branch can have one. Protocol steps that answer override this.</summary>
    public virtual bool IsBodyWriter => Category == ProcessorCategories.BodyWriter;

    public virtual bool RunsLast => false;

    public abstract IReadOnlyList<ProcessorField> Fields { get; }

    public JsonObject? DefaultSettings => JsonSerializer.SerializeToNode(new TSettings(), SerializerOptions) as JsonObject;

    public IReadOnlyList<(string Path, string Error)> ReadProblems(JsonObject settings)
    {
        try
        {
            settings.Deserialize<TSettings>(SerializerOptions);
            return [];
        }
        catch (JsonException ex)
        {
            var path = ex.Path is { Length: > 2 } p && p.StartsWith("$.", StringComparison.Ordinal) ? p[2..] : string.Empty;
            return [(path, ex.Message)];
        }
    }

    public Task ExecuteAsync(ProcessorContext context, JsonObject settings, CancellationToken cancellationToken)
    {
        TSettings typed;
        try
        {
            typed = settings.Deserialize<TSettings>(SerializerOptions) ?? new TSettings();
        }
        catch (JsonException ex)
        {
            throw new ProcessorException($"Invalid settings: {ex.Message}");
        }

        return ExecuteAsync(context, typed, cancellationToken);
    }

    public string? SecretDestination(JsonObject settings)
    {
        try
        {
            return SecretDestination(settings.Deserialize<TSettings>(SerializerOptions) ?? new TSettings());
        }
        catch (JsonException)
        {
            return null; // Settings we can't read are refused before they're saved or run.
        }
    }

    /// <inheritdoc cref="IProcessor.SecretDestination"/>
    protected virtual string? SecretDestination(TSettings settings) => null;

    protected abstract Task ExecuteAsync(ProcessorContext context, TSettings settings, CancellationToken cancellationToken);
}
