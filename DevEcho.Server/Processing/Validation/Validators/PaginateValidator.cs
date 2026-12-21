using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>
/// The list expression is required and compiles (generic); the query parameter names for the chosen style are set,
/// written out and different from each other; the default page size is no more than the largest allowed.
/// </summary>
public sealed class PaginateValidator : IProcessorValidator
{
    public string Type => PaginateProcessor.TypeName;

    private static readonly string[] Params = ["pageParam", "sizeParam", "offsetParam", "limitParam", "cursorParam"];

    public void Validate(SettingsScope s, StepContext step)
    {
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in Params.Where(s.IsVisible))
        {
            if (s.IsEmpty(key) || !s.Literal(key))
            {
                continue;
            }

            var name = s.Value(key);
            if (name.Any(c => char.IsWhiteSpace(c) || c is '&' or '=' or '?' or '#'))
            {
                s.Error(key, "Use a plain name, e.g. page, without spaces or & = ? #.");
            }
            else if (seen.TryGetValue(name, out var other))
            {
                s.Error(key, $"{s.Label(other)} already uses {name}. Each needs its own name.");
            }
            else
            {
                seen[name] = key;
            }
        }

        s.NotMoreThan("defaultSize", "maxSize", "The default page size can't be more than the largest page size allowed.");
    }
}
