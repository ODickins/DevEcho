using System.Text.Json.Nodes;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Validation;

namespace DevEcho.Tests;

/// <summary>The reusable checks in Processing/Validation: value checks, the settings scope and the generic field rules.</summary>
public sealed class ValidationToolkitTests
{
    [Theory]
    [InlineData("https://api.example.com/a?b=1", true)]
    [InlineData("http://localhost:8080", true)]
    [InlineData("", false)]
    [InlineData("api.example.com", false)]
    [InlineData("ftp://files.example.com", false)]
    [InlineData("https://exa mple.com", false)]
    public void Http_url(string value, bool ok) => Assert.Equal(ok, ValueChecks.HttpUrl(value) is null);

    [Theory]
    [InlineData("smtp.example.com", false, true)]
    [InlineData("127.0.0.1", false, true)]
    [InlineData("smtp.example.com:587", true, true)]
    [InlineData("[::1]:25", true, true)]
    [InlineData("smtp.example.com:587", false, false)]
    [InlineData("smtp.example.com:99999", true, false)]
    [InlineData("http://smtp.example.com", false, false)]
    [InlineData("bad host", false, false)]
    public void Host_name(string value, bool allowPort, bool ok) => Assert.Equal(ok, ValueChecks.HostName(value, allowPort) is null);

    [Theory]
    [InlineData("X-Request-Id", true)]
    [InlineData("Content-Type", true)]
    [InlineData("X Request", false)]
    [InlineData("X-Name:", false)]
    [InlineData("Ünicode", false)]
    [InlineData("", false)]
    public void Header_name(string value, bool ok) => Assert.Equal(ok, ValueChecks.HeaderName(value) is null);

    [Fact]
    public void Header_value_and_lists()
    {
        Assert.Null(ValueChecks.HeaderValue("Bearer abc"));
        Assert.NotNull(ValueChecks.HeaderValue("a\r\nSet-Cookie: x"));
        Assert.Null(ValueChecks.HeaderNameList("Authorization, Content-Type"));
        Assert.NotNull(ValueChecks.HeaderNameList("Authorization; Content-Type"));
        Assert.Null(ValueChecks.HeaderNameList("*, X-A", allowStar: true));
    }

    [Theory]
    [InlineData("application/json", true)]
    [InlineData("text/plain; charset=utf-8", true)]
    [InlineData("", true)]
    [InlineData("json", false)]
    [InlineData("text plain", false)]
    public void Media_type(string value, bool ok) => Assert.Equal(ok, ValueChecks.MediaType(value) is null);

    [Fact]
    public void Json_schema_and_openapi()
    {
        Assert.Null(ValueChecks.Json("{ \"a\": [1, 2] }"));
        Assert.StartsWith("This is not valid JSON", ValueChecks.Json("{ a: 1 }"));
        Assert.Null(ValueChecks.JsonSchema("{ \"type\": \"object\", \"required\": [\"id\"] }"));
        Assert.NotNull(ValueChecks.JsonSchema("[1, 2"));
        Assert.Null(ValueChecks.OpenApi("{ \"openapi\": \"3.0.0\", \"paths\": {} }"));
        Assert.Equal("The OpenAPI description has no paths.", ValueChecks.OpenApi("openapi: 3.0.0"));
    }

    [Fact]
    public void Regex_compiles_with_a_timeout()
    {
        Assert.Null(ValueChecks.Regex("^ord_[0-9]+$"));
        Assert.StartsWith("This is not a valid regular expression", ValueChecks.Regex("(unclosed"));
    }

    [Fact]
    public void Templates_and_expressions_compile_only()
    {
        Assert.True(ValueChecks.IsTemplate("Hi {{ name }}"));
        Assert.False(ValueChecks.IsTemplate("Hi"));
        Assert.Empty(ValueChecks.Template("{{ request.path | string.upcase }}"));
        Assert.NotEmpty(ValueChecks.Template("{{ if }}"));
        Assert.Empty(ValueChecks.Expression("vars.a + 1"));
        Assert.NotEmpty(ValueChecks.Expression("vars.a +"));
    }

    [Theory]
    [InlineData("result", true)]
    [InlineData("crm_reply2", true)]
    [InlineData("2nd", false)]
    [InlineData("my-name", false)]
    [InlineData("", false)]
    public void Identifier(string value, bool ok) => Assert.Equal(ok, ValueChecks.Identifier(value) is null);

    [Fact]
    public void Numbers_dates_emails_and_keys()
    {
        Assert.Null(ValueChecks.WholeNumber(JsonValue.Create(5), 1, 10));
        Assert.Null(ValueChecks.WholeNumber(JsonValue.Create("5"), 1, 10));
        Assert.Equal("Enter a whole number between 1 and 10.", ValueChecks.WholeNumber(JsonValue.Create(11), 1, 10));
        Assert.NotNull(ValueChecks.WholeNumber(JsonValue.Create(2.5), 1, 10));
        Assert.NotNull(ValueChecks.WholeNumber(JsonValue.Create("{{ 5 }}"), 1, 10));

        Assert.Null(ValueChecks.Date("Tue, 15 Nov 1994 08:12:31 GMT"));
        Assert.NotNull(ValueChecks.Date("someday"));
        Assert.Null(ValueChecks.EmailAddresses("Dev <dev@localhost>, ops@localhost"));
        Assert.NotNull(ValueChecks.EmailAddresses("dev at localhost"));
        Assert.NotNull(ValueChecks.RsaPublicKey("not a key"));

        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        Assert.Null(ValueChecks.RsaPublicKey(rsa.ExportSubjectPublicKeyInfoPem()));
    }

    private static readonly IReadOnlyList<ProcessorField> Fields =
    [
        new("mode", "Mode", ProcessorFieldKinds.Select, JsonValue.Create("a"), Options: ["a", "b"]),
        new("signing", "Signing", ProcessorFieldKinds.Select, JsonValue.Create("x"), Options: ["x", "y"], VisibleWhen: "mode=a"),
        new("secret", "Secret", ProcessorFieldKinds.Text, null, VisibleWhen: "signing=x", Required: true),
        new("count", "Count", ProcessorFieldKinds.Number, JsonValue.Create(1), Min: 1, Max: 5),
        new("on", "On", ProcessorFieldKinds.Switch, JsonValue.Create(true)),
        new("rows", "Rows", ProcessorFieldKinds.Rows, new JsonArray(), Columns: [new("name", "Name", ProcessorFieldKinds.Text, JsonValue.Create(""))]),
        new("low", "Low", ProcessorFieldKinds.Number, JsonValue.Create(1)),
        new("high", "High", ProcessorFieldKinds.Number, JsonValue.Create(2)),
    ];

    private static (SettingsScope Scope, ValidationErrors Errors) Scope(string json)
    {
        var errors = new ValidationErrors();
        return (new SettingsScope(JsonNode.Parse(json)!.AsObject(), "step", Fields, errors), errors);
    }

    [Fact]
    public void Visibility_follows_chains_of_visible_when()
    {
        Assert.True(Scope("""{ "mode": "a" }""").Scope.IsVisible("secret"));
        // signing still says x, but signing is hidden in mode b, so secret is hidden too.
        Assert.False(Scope("""{ "mode": "b", "signing": "x" }""").Scope.IsVisible("secret"));
    }

    [Fact]
    public void Field_rules_check_required_ranges_choices_and_switches()
    {
        var (scope, errors) = Scope("""{ "mode": "c", "count": 9, "on": "yes", "rows": [ { "name": 3 } ] }""");
        FieldRules.Apply(scope);
        var all = errors.ToDictionary();
        Assert.Equal(["\"c\" is not one of the choices for Mode. Pick one from the list."], all["step.mode"]);
        Assert.Equal(["Enter a whole number between 1 and 5."], all["step.count"]);
        Assert.Equal(["On should be on or off."], all["step.on"]);
        Assert.Equal(["Name should be text."], all["step.rows[0].name"]);
        Assert.False(all.ContainsKey("step.secret")); // hidden: mode c hides signing, which hides secret

        (scope, errors) = Scope("""{ "mode": "a" }""");
        FieldRules.Apply(scope);
        Assert.Equal(["Secret is required."], errors.ToDictionary()["step.secret"]);
    }

    [Fact]
    public void Scope_cross_field_and_row_helpers()
    {
        var (scope, errors) = Scope("""{ "low": 5, "high": 2, "rows": [ { "name": "a" }, { "name": "b" }, { "name": "A" } ] }""");
        scope.NotMoreThan("low", "high", "Low can't be more than High.");
        scope.UniqueInRows("rows", "name", name => $"{name} again.", ignoreCase: true);
        var all = errors.ToDictionary();
        Assert.Equal(["Low can't be more than High."], all["step.low"]);
        Assert.Equal(["A again."], all["step.rows[2].name"]);
        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void First_message_for_a_field_wins_and_summaries_count_fields()
    {
        var errors = new ValidationErrors();
        Assert.Null(errors.Summary());
        Assert.True(errors.TryAdd("a", "first"));
        Assert.False(errors.TryAdd("a", "second"));
        Assert.Equal("1 field needs fixing.", errors.Summary());
        errors.Add("b", "x");
        errors.Add("b", "y");
        Assert.Equal("2 fields need fixing.", errors.Summary());
        Assert.Equal(["x", "y"], errors.ToDictionary()["b"]);
    }
}
