using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.OpenApi;

namespace DevEcho.Server.OpenApi;

/// <summary>A value in a template: either fixed (<see cref="Literal"/>) or a Scriban expression without braces.</summary>
/// <param name="IsText">Goes in quotes in JSON.</param>
/// <param name="Plain">The text never needs escaping, so it can sit between quotes as it is: "{{ fake.email }}".</param>
internal sealed record FakeValue(JsonNode? Literal, string? Expression, bool IsText, bool Plain = false)
{
    public static FakeValue Fixed(JsonNode? value) => new(value, null, value is JsonValue v && v.TryGetValue<string>(out _));
    public static FakeValue Text(string expression, bool plain = true) => new(null, expression, true, plain);
    public static FakeValue Raw(string expression) => new(null, expression, false);

    /// <summary>As JSON inside a template.</summary>
    public string ToJson() => Expression is null ? FakeValues.EscapeTemplate(FakeValues.ToJson(Literal))
        : !IsText ? $"{{{{ {Expression} }}}}"
        : Plain ? $"\"{{{{ {Expression} }}}}\""
        : $"{{{{ {FakeValues.Group(Expression)} | to_json }}}}";

    /// <summary>As plain text inside a template (a header, a query value, a text body).</summary>
    public string ToText() => Expression is null
        ? FakeValues.EscapeTemplate(LiteralText)
        : $"{{{{ {Expression} }}}}";

    /// <summary>As the text of an XML element or attribute inside a template.</summary>
    public string ToXml() => Expression is null
        ? FakeValues.EscapeTemplate(System.Security.SecurityElement.Escape(LiteralText) ?? string.Empty)
        : IsText && !Plain ? $"{{{{ {FakeValues.Group(Expression)} | xml.escape }}}}" : $"{{{{ {Expression} }}}}";

    private string LiteralText => Literal is JsonValue v && v.TryGetValue<string>(out var text) ? text : FakeValues.ToJson(Literal);
}

/// <summary>
/// Picks believable fake data for a schema: enums and formats first, then what the property's name suggests
/// ("firstName", "unit_price", "createdAt"), within the schema's limits.
/// </summary>
internal static partial class FakeValues
{
    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions RelaxedIndented = new(Relaxed) { WriteIndented = true };

    /// <summary>Enough choices to look varied without filling the template with a list of every country.</summary>
    private const int MaxEnumValues = 12;

    public static string ToJson(JsonNode? node, bool indented = false) =>
        node is null ? "null" : node.ToJsonString(indented ? RelaxedIndented : Relaxed);

    /// <summary>Text from the spec that goes into a template as it is: braces in it must not start template code.</summary>
    public static string EscapeTemplate(string text) => TemplateStart().Replace(text, m => $"{{{{ \"{m.Value}\" }}}}");

    /// <summary>Brackets around anything more than one name, so a pipe or ?? applies to the whole expression.</summary>
    public static string Group(string expression) => SingleName().IsMatch(expression) ? expression : $"({expression})";

    /// <summary>request.json.name, or request.json["first-name"] when the name isn't an identifier.</summary>
    public static string Member(string owner, string name) =>
        Identifier().IsMatch(name) ? $"{owner}.{name}" : $"{owner}[{ToJson(JsonValue.Create(name))}]";

    /// <summary>"petId", "pet_id" and "Pet-Id" are the same name.</summary>
    public static string NormalizeName(string? name) =>
        new((name ?? string.Empty).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>A value for a scalar schema.</summary>
    /// <param name="owner">What the value belongs to (schema or parent property), so a customer's name is a person and a product's isn't.</param>
    /// <param name="preferExample">Use the spec's example when there is one.</param>
    public static FakeValue For(SchemaShape shape, string? name, string? owner, bool preferExample)
    {
        if (shape.Const is { } constant)
        {
            // The reader hands const over as text, whatever its type, and writes true as "True".
            return FakeValue.Fixed(shape.Type switch
            {
                JsonSchemaType.Boolean => ParseOr(constant.GetValue<string>().ToLowerInvariant(), constant),
                JsonSchemaType.Integer or JsonSchemaType.Number => ParseOr(constant.GetValue<string>(), constant),
                _ => constant,
            });
        }

        if (preferExample && Example(shape) is { } example)
        {
            return FakeValue.Fixed(example);
        }

        if (shape.Enum is { } values)
        {
            var choices = values.Where(v => v is not null && !v.IsJsonNullSentinel() && v.GetValueKind() != JsonValueKind.Null).Take(MaxEnumValues).ToList();
            return choices.Count switch
            {
                0 => FakeValue.Fixed(null),
                1 => FakeValue.Fixed(choices[0]),
                _ => new FakeValue(null, $"fake.pick [{string.Join(", ", choices.Select(c => ToJson(c)))}]", choices[0].GetValueKind() == JsonValueKind.String),
            };
        }

        return shape.Type switch
        {
            JsonSchemaType.Boolean => Boolean(name),
            JsonSchemaType.Integer => Integer(shape, name),
            JsonSchemaType.Number => Number(shape, name),
            _ => String(shape, name, owner),
        };
    }

    private static JsonNode? Example(SchemaShape shape) =>
        // Swagger tools write "string" when nobody gave an example.
        shape.Example is JsonValue value && !(value.TryGetValue<string>(out var text) && text == "string") ? value : null;

    private static JsonNode ParseOr(string text, JsonNode fallback)
    {
        try
        {
            return JsonNode.Parse(text) ?? fallback;
        }
        catch (JsonException)
        {
            return fallback;
        }
    }

    private static FakeValue Boolean(string? name) => NormalizeName(name) switch
    {
        "success" or "succeeded" or "ok" or "valid" or "isvalid" => FakeValue.Raw("true"),
        "error" or "haserror" or "failed" => FakeValue.Raw("false"),
        _ => FakeValue.Raw("fake.random.bool"),
    };

    private static FakeValue Integer(SchemaShape shape, string? name)
    {
        var n = NormalizeName(name);
        var limited = shape.Minimum is not null || shape.Maximum is not null || shape.MultipleOf is not null;
        if (!limited && (shape.Format is "unix-time" or "timestamp" || IsMoment(name)))
        {
            return FakeValue.Raw(IsAhead(n) ? "date.now | date.add_days 30 | date.to_string \"%s\"" : "date.now | date.to_string \"%s\"");
        }

        var (low, high) = n switch
        {
            _ when n.EndsWith("quantity", StringComparison.Ordinal) || n is "qty" => (1m, 10m),
            "age" => (18m, 90m),
            "year" or "manufactureyear" or "yearofmanufacture" => (2005m, 2025m),
            "month" => (1m, 12m),
            "day" => (1m, 28m),
            _ when n.EndsWith("percent", StringComparison.Ordinal) || n.EndsWith("percentage", StringComparison.Ordinal) => (0m, 100m),
            _ when IsMoney(n) => (100m, 25000m),
            _ when n is "id" || (name ?? string.Empty).EndsWith("Id", StringComparison.Ordinal) || n.EndsWith("number", StringComparison.Ordinal) => (1000m, 99999m),
            _ => (1m, 1000m),
        };
        (low, high) = Limit(shape, low, high, 1);
        var step = shape.MultipleOf is { } multiple && multiple == decimal.Truncate(multiple) && multiple > 1 ? multiple : 1;
        return Between(Math.Ceiling(low / step), Math.Floor(high / step)) switch
        {
            var picked when step == 1 => FakeValue.Raw(picked),
            var picked => FakeValue.Raw($"({picked}) * {Text(step)}"),
        };
    }

    private static FakeValue Number(SchemaShape shape, string? name)
    {
        var n = NormalizeName(name);
        var limited = shape.Minimum is not null || shape.Maximum is not null || shape.MultipleOf is not null;
        if (!limited && n is "lat" or "latitude")
        {
            return FakeValue.Raw("fake.address.latitude");
        }

        if (!limited && n is "lng" or "lon" or "long" or "longitude")
        {
            return FakeValue.Raw("fake.address.longitude");
        }

        var (low, high) = n switch
        {
            _ when n.EndsWith("rating", StringComparison.Ordinal) => (1m, 5m),
            _ when n.EndsWith("percent", StringComparison.Ordinal) || n.EndsWith("percentage", StringComparison.Ordinal) => (0m, 100m),
            _ when n.EndsWith("rate", StringComparison.Ordinal) || n is "probability" or "confidence" or "score" => (0m, 1m),
            _ => (1m, 500m),
        };

        // Whole steps of the smallest unit, then scaled: 1234 becomes 12.34.
        var step = shape.MultipleOf ?? 0.01m;
        (low, high) = Limit(shape, low, high, step);
        var picked = Between(Math.Ceiling(low / step), Math.Floor(high / step));
        return step switch
        {
            0.01m => FakeValue.Raw($"({picked}) / 100.0"),
            1m => FakeValue.Raw(picked),
            _ => FakeValue.Raw($"({picked}) * {Text(step)} | math.round 6"),
        };
    }

    /// <summary>The usual range for a name, moved inside the schema's limits.</summary>
    private static (decimal Low, decimal High) Limit(SchemaShape shape, decimal low, decimal high, decimal step)
    {
        var min = shape.Minimum + (shape.MinimumExcluded ? step : 0);
        var max = shape.Maximum - (shape.MaximumExcluded ? step : 0);
        if (low >= (min ?? low) && high <= (max ?? high))
        {
            return (low, high);
        }

        // Outside the limits, so go by those alone (int32's own limits say nothing about the value, though).
        var span = high - low;
        return (min, max) switch
        {
            ({ } a, { } b) => (a, Math.Max(a, Math.Min(b, a > int.MinValue && b - a > 1_000_000 ? a + span : b))),
            ({ } a, null) => (a, a + span),
            (null, { } b) => (b - span, b),
            _ => (low, high),
        };
    }

    private static string Between(decimal low, decimal high)
    {
        var a = Math.Clamp(low, int.MinValue, int.MaxValue);
        var b = Math.Clamp(Math.Max(low, high), int.MinValue, int.MaxValue);
        return a == b ? Text(a) : $"fake.between {Argument(a)} {Argument(b)}";
    }

    /// <summary>A negative number as an argument needs brackets, or it reads as a minus.</summary>
    private static string Argument(decimal value) => value < 0 ? $"({Text(value)})" : Text(value);

    private static string Text(decimal value) => value.ToString("0.############", CultureInfo.InvariantCulture);

    private static FakeValue String(SchemaShape shape, string? name, string? owner)
    {
        if (shape.Format?.ToLowerInvariant() is "date-time" or "datetime" or "date")
        {
            var moment = Moment(NormalizeName(name));
            return shape.Format.Equals("date", StringComparison.OrdinalIgnoreCase) ? moment with { Expression = $"{moment.Expression} | string.slice 0 10" } : moment;
        }

        if (ByFormat(shape.Format) is { } formatted)
        {
            return formatted;
        }

        var guess = ByName(name, owner);
        if (guess is null || shape.Pattern is not null)
        {
            // A guess would most likely break the pattern, so the spec's own example or default comes first.
            if ((Example(shape) ?? shape.Default) is JsonValue sample && sample.GetValueKind() == JsonValueKind.String)
            {
                return FakeValue.Fixed(sample);
            }

            if (shape.Pattern is not null && PatternSample.For(shape.Pattern, shape.MinLength, shape.MaxLength) is { } matching)
            {
                return FakeValue.Fixed(matching);
            }

            guess ??= FakeValue.Text("fake.word");
        }

        if (guess.Expression is not { } expression)
        {
            return guess;
        }

        if (shape.MinLength is > 3 and var min && min > ShortestOf(expression))
        {
            // Letters and digits of the length asked for: keys, tokens and codes are what usually has one.
            var length = Math.Min(min, 1000);
            var ids = string.Join(" + ", Enumerable.Repeat("guid", (length + 31) / 32));
            return FakeValue.Text($"({ids}) | string.remove \"-\" | string.slice 0 {length}");
        }

        // Names and words stay well under 40 characters; sentences and links may not.
        if (shape.MaxLength is > 0 and var max && max < (expression.Contains("sentence", StringComparison.Ordinal) || expression.Contains("url", StringComparison.Ordinal) ? 200 : 40))
        {
            expression = $"{Group(expression)} | string.slice 0 {max}";
        }

        return guess with { Expression = expression };
    }

    /// <summary>The shortest text we expect from a guess.</summary>
    private static int ShortestOf(string expression) => expression switch
    {
        "guid" => 36,
        "fake.date_past" or "fake.date_future" => 20,
        "fake.sentence" => 15,
        "fake.email" or "fake.url" or "fake.ipv4" => 7,
        _ => 3,
    };

    private static FakeValue? ByFormat(string? format) => format?.ToLowerInvariant() switch
    {
        "uuid" or "guid" => FakeValue.Text("guid"),
        "time" => FakeValue.Text("fake.date_past | string.slice 11 9"),
        "duration" => FakeValue.Fixed("PT15M"),
        "email" or "idn-email" => FakeValue.Text("fake.email"),
        "uri" or "url" or "iri" or "uri-reference" or "iri-reference" => FakeValue.Text("fake.url"),
        "hostname" or "idn-hostname" => FakeValue.Text("fake.internet.domain_name"),
        "ipv4" or "ip" => FakeValue.Text("fake.ipv4"),
        "ipv6" => FakeValue.Text("fake.internet.ipv6"),
        "phone" or "phone-number" => FakeValue.Text("fake.phone.phone_number"),
        "byte" => FakeValue.Fixed("ZmFrZSBkYXRh"), // "fake data"
        "password" => FakeValue.Text("fake.random.uuid"),
        _ => null,
    };

    /// <summary>What a property's name suggests, or null when it says nothing.</summary>
    private static FakeValue? ByName(string? name, string? owner)
    {
        var n = NormalizeName(name);
        if (n.Length == 0)
        {
            return null;
        }

        bool Is(params ReadOnlySpan<string> names) => names.Contains(n);
        bool Ends(params ReadOnlySpan<string> endings)
        {
            foreach (var ending in endings)
            {
                if (n.EndsWith(ending, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        if (Is("id", "uuid", "guid", "key", "etag") || IdSuffix().IsMatch(name!))
        {
            return FakeValue.Text("guid");
        }

        if (IsMoment(name))
        {
            return Moment(n);
        }

        if (Ends("email", "emailaddress"))
        {
            return FakeValue.Text("fake.email");
        }

        if (Ends("firstname", "givenname", "forename"))
        {
            return FakeValue.Text("fake.first_name", plain: false);
        }

        if (Ends("lastname", "surname", "familyname"))
        {
            return FakeValue.Text("fake.last_name", plain: false);
        }

        if (Ends("username", "login", "nickname", "screenname"))
        {
            return FakeValue.Text("fake.username");
        }

        if (Is("companyname", "company", "organisation", "organization", "organisationname", "organizationname", "employer"))
        {
            return FakeValue.Text("fake.company.company_name", plain: false);
        }

        if (Is("fullname", "customername", "contactname", "author", "authorname", "owner", "ownername", "assignee", "cardholder", "cardholdername", "recipientname"))
        {
            return FakeValue.Text("fake.name", plain: false);
        }

        if (Is("productname", "itemname"))
        {
            return FakeValue.Text("fake.commerce.product_name", plain: false);
        }

        if (Is("name", "displayname"))
        {
            return NameFor(NormalizeName(owner));
        }

        if (Ends("phone", "phonenumber", "mobile", "mobilenumber", "telephone", "tel", "msisdn"))
        {
            return FakeValue.Text("fake.phone.phone_number");
        }

        if (Ends("postcode", "postalcode", "zipcode", "zip"))
        {
            return FakeValue.Text("fake.postcode");
        }

        if (Ends("street", "streetaddress", "addressline1", "address1", "line1") || Is("address"))
        {
            return FakeValue.Text("fake.street", plain: false);
        }

        if (Ends("city", "town", "locality"))
        {
            return FakeValue.Text("fake.city", plain: false);
        }

        if (Is("county", "region"))
        {
            return FakeValue.Text("fake.address.county", plain: false);
        }

        if (Ends("countrycode"))
        {
            return FakeValue.Text("fake.address.country_code");
        }

        if (Ends("country", "countryname"))
        {
            return FakeValue.Text("fake.country", plain: false);
        }

        if (Ends("currency", "currencycode"))
        {
            return FakeValue.Text("fake.pick [\"GBP\", \"EUR\", \"USD\"]");
        }

        if (Is("language", "locale", "languagecode"))
        {
            return FakeValue.Text("fake.pick [\"en-GB\", \"en-US\", \"fr-FR\"]");
        }

        if (Is("timezone", "tz"))
        {
            return FakeValue.Fixed("Europe/London");
        }

        if (Ends("url", "uri", "href", "link", "website"))
        {
            return FakeValue.Text("fake.url");
        }

        if (Ends("ipaddress") || Is("ip"))
        {
            return FakeValue.Text("fake.ipv4");
        }

        if (Is("iban"))
        {
            return FakeValue.Text("fake.iban");
        }

        if (Is("vin", "chassisnumber"))
        {
            return FakeValue.Text("fake.vehicle.vin");
        }

        if (Is("make", "manufacturer"))
        {
            return FakeValue.Text("fake.vehicle.manufacturer", plain: false);
        }

        if (Is("colour", "color"))
        {
            return FakeValue.Text("fake.commerce.color", plain: false);
        }

        if (Is("jobtitle", "occupation"))
        {
            return FakeValue.Text("fake.person.job_title", plain: false);
        }

        if (Is("category", "department"))
        {
            return FakeValue.Text("fake.commerce.department", plain: false);
        }

        if (Ends("filename"))
        {
            return FakeValue.Text("fake.system.file_name");
        }

        if (Is("sku", "barcode", "ean"))
        {
            return FakeValue.Text("fake.commerce.ean13");
        }

        if (Ends("description", "summary", "message", "comment", "notes", "note", "text", "detail", "details", "reason", "body", "content", "title", "subject", "bio"))
        {
            return FakeValue.Text("fake.sentence", plain: false);
        }

        if (IsMoney(n))
        {
            return FakeValue.Text("fake.price");
        }

        return null;
    }

    private static FakeValue NameFor(string owner)
    {
        bool Has(params ReadOnlySpan<string> words)
        {
            foreach (var word in words)
            {
                if (owner.Contains(word, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        return Has("company", "organisation", "organization", "supplier", "vendor", "merchant") ? FakeValue.Text("fake.company.company_name", plain: false)
            : Has("product", "item", "catalog") ? FakeValue.Text("fake.commerce.product_name", plain: false)
            : Has("categor", "department") ? FakeValue.Text("fake.commerce.department", plain: false)
            : Has("person", "people", "user", "customer", "contact", "author", "employee", "member", "owner", "driver", "patient", "student", "recipient", "sender", "buyer", "seller", "client", "guest", "passenger")
                ? FakeValue.Text("fake.name", plain: false)
            : Has("pet", "animal", "dog", "cat") ? FakeValue.Text("fake.first_name", plain: false)
            : FakeValue.Text("fake.word");
    }

    /// <summary>createdAt, updated_at, orderDate, timestamp...: a point in time.</summary>
    private static bool IsMoment(string? name) => name is not null && MomentName().IsMatch(name);

    private static FakeValue Moment(string normalized) => FakeValue.Text(IsAhead(normalized) ? "fake.date_future" : "fake.date_past");

    /// <summary>Things expire and fall due in the future; everything else has happened.</summary>
    private static bool IsAhead(string normalized) =>
        new[] { "expir", "due", "until", "scheduled", "next" }.Any(w => normalized.Contains(w, StringComparison.Ordinal));

    private static bool IsMoney(string normalized) =>
        normalized is "total" or "subtotal" or "tax" or "vat" || new[] { "price", "amount", "cost", "balance", "fee", "totalprice" }.Any(e => normalized.EndsWith(e, StringComparison.Ordinal));

    [GeneratedRegex(@"\{\{|\{%+\{")]
    private static partial Regex TemplateStart();

    [GeneratedRegex(@"^[A-Za-z_][\w.]*$")]
    private static partial Regex SingleName();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"([a-z0-9](Id|ID|Uuid|Guid)|[_\-](id|uuid|guid))$")]
    private static partial Regex IdSuffix();

    [GeneratedRegex(@"([a-z]At|_at|[a-z]On|_on|[a-z](Date|Time|DateTime|Timestamp)|_(date|time|datetime|timestamp))$|^(date|dateTime|datetime|timestamp|created|updated|modified)$")]
    private static partial Regex MomentName();
}
