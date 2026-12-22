using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DevEcho.Server.OpenApi;

/// <summary>
/// Makes text that matches a simple pattern, such as ^AC[0-9a-f]{32}$ or ^\d{2}-\d{2}-\d{2}$: a run of characters,
/// classes and counts. Patterns with groups or alternatives give null; the caller then goes by name instead.
/// </summary>
public static partial class PatternSample
{
    private const int MaxLength = 1000;

    public static string? For(string pattern, int? minLength = null, int? maxLength = null)
    {
        var body = pattern.TrimStart('^');
        if (body.EndsWith('$') && !body.EndsWith("\\$", StringComparison.Ordinal))
        {
            body = body[..^1];
        }

        var parts = Part().Matches(body);
        if (parts.Count == 0 || parts.Sum(p => p.Length) != body.Length)
        {
            return null;
        }

        try
        {
            // The same pattern always gives the same text, so importing twice gives the same flows.
            var random = new Random(pattern.Aggregate(17, (hash, c) => unchecked((hash * 31) + c)));
            // Open-ended parts (+, *, {2,}) stretch until the text is long enough.
            for (var extra = 0; extra <= Math.Min(minLength ?? 0, MaxLength); extra++)
            {
                var text = new StringBuilder();
                foreach (var part in parts.Cast<Match>())
                {
                    var choices = Choices(part.Groups["one"].Value);
                    for (var i = Count(part.Groups["count"].Value, extra); i > 0 && text.Length <= MaxLength; i--)
                    {
                        text.Append(choices[random.Next(choices.Count)]);
                    }
                }

                if (text.Length >= (minLength ?? 0))
                {
                    var sample = text.ToString();
                    return sample.Length <= Math.Min(maxLength ?? MaxLength, MaxLength)
                        && Regex.IsMatch(sample, pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100)) ? sample : null;
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            // Not a pattern .NET reads.
        }

        return null;
    }

    /// <summary>The letters, digits and common symbols a one-character pattern takes.</summary>
    private static List<char> Choices(string one)
    {
        var matcher = new Regex($"^{one}$", RegexOptions.None, TimeSpan.FromMilliseconds(100));
        List<char> Among(string characters) => [.. characters.Where(c => matcher.IsMatch(c.ToString()))];
        var choices = Among("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");
        choices = choices.Count > 0 ? choices : Among("-_.:/ @+#,;=&%$!?*()[]{}<>|~^'\"\\`£€");
        return choices.Count > 0 ? choices : throw new ArgumentException("Nothing we know matches.");
    }

    private static int Count(string count, int extra)
    {
        static int Number(string text) => int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
        switch (count)
        {
            case "": return 1;
            case "?": return 0;
            case "*" or "+": return 1 + extra;
        }

        var limits = count.Trim('{', '}').Split(',');
        var least = Math.Min(Number(limits[0]), MaxLength + 1);
        return limits switch
        {
            [_] => least,
            [_, ""] => least + extra,
            _ => Math.Min(least + extra, Number(limits[1])),
        };
    }

    [GeneratedRegex(@"(?<one>\[(?:\\.|[^\]\\])+\]|\\[dws\W_]|[^\\\[\](){}.*+?|^$]|\.)(?<count>\?|\*|\+|\{\d{1,6}(?:,\d{0,6})?\})?", RegexOptions.CultureInvariant)]
    private static partial Regex Part();
}
