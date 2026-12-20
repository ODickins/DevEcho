namespace DevEcho.Tests;

/// <summary>Save-time rules for the round 7 processors.</summary>
[Collection(ValidationCollection.Name)]
public sealed class MoreProcessorValidatorTests(ValidationFixture fixture)
{
    private const string Step = "branches[0].processors[1]";

    [Theory]
    [InlineData("static-body", """{ "contentType": "text/plain", "body": "{{ this is not scriban" }""")]
    [InlineData("async-job", """{ "mode": "start", "jobUrl": "/jobs/{{ job.id }}", "resultContentType": "application/json" }""")]
    [InlineData("async-job", """{ "mode": "status", "jobId": "{{ request.route.id }}" }""")]
    [InlineData("multipart-response", """{ "subtype": "mixed", "parts": [ { "name": "a", "contentType": "text/plain", "body": "x" } ] }""")]
    [InlineData("record-replay", """{ "baseUrl": "https://api.example.com", "storeName": "recordings" }""")]
    [InlineData("idempotency-key", """{ "headerName": "Idempotency-Key" }""")]
    [InlineData("weighted-random", """{ "outcomes": [ { "weight": 9, "outcome": "continue" }, { "weight": 1, "outcome": "respond", "status": 503 } ] }""")]
    [InlineData("graphql", """{ "operations": [ { "operation": "GetUser", "when": "vars.graphql.variables.id == 1", "data": "{ \"user\": null }" } ] }""")]
    [InlineData("soap-xml", """{ "values": [ { "name": "id", "xpath": "//Body/*[1]/id" } ] }""")]
    [InlineData("websocket", """{ "rules": [ { "match": "regex", "pattern": "^ping$", "reply": "pong" } ] }""")]
    [InlineData("grpc", """{ "protoFileId": "0197a0a0-0000-7000-8000-000000000001", "method": "greet.Greeter/SayHello", "response": "{ \"message\": \"hi\" }" }""")]
    [InlineData("oauth-server", """{ "issuerPath": "/oauth", "subject": "user", "clients": [ { "clientId": "web", "redirectUris": "http://localhost:3000/cb, myapp://cb" } ] }""")]
    [InlineData("set-cookie", """{ "cookies": [ { "action": "set", "name": "session", "value": "{{ guid }}" } ], "path": "/", "sameSite": "none", "secure": true }""")]
    [InlineData("transform-json", """{ "source": "request", "language": "jmespath", "expression": "{ id: order.id }", "output": "body" }""")]
    [InlineData("log", """{ "message": "hi {{ request.path }}" }""")]
    [InlineData("webhook-signature", """{ "style": "github", "secret": "s", "payload": "{}", "saveAs": "signed" }""")]
    [InlineData("latency-profile", """{ "minMs": 10, "p50Ms": 100, "p95Ms": 400, "p99Ms": 900, "maxMs": 2000 }""")]
    [InlineData("cold-start", """{ "idleMinutes": 5, "coldMs": 3000, "warmMs": 0 }""")]
    [InlineData("load-latency", """{ "baseMs": 50, "perRequestMs": 100, "maxMs": 5000, "overloadAt": 20 }""")]
    [InlineData("time-window", """{ "days": "Mon-Fri,Sun", "from": "22:00", "to": "06:00", "timeZone": "Europe/London", "then": "continue", "saveAs": "window" }""")]
    [InlineData("freeze-clock", """{ "mode": "fixed", "at": "2028-02-29T12:00:00Z" }""")]
    [InlineData("freeze-clock", """{ "mode": "fixed", "at": "{{ request.query.at }}" }""")]
    [InlineData("freeze-clock", """{ "mode": "shift", "shift": "-7.00:00:00" }""")]
    public void Valid_settings_pass(string type, string settings) =>
        Assert.Empty(fixture.CheckOne(type, settings));

    [Theory]
    [InlineData("latency-profile", """{ "minMs": 10, "p50Ms": 500, "p95Ms": 400, "p99Ms": 900, "maxMs": 2000 }""", "p50Ms")]
    [InlineData("load-latency", """{ "baseMs": 900, "perRequestMs": 1, "maxMs": 100 }""", "baseMs")]
    [InlineData("time-window", """{ "days": "Funday", "from": "02:00", "to": "03:00", "timeZone": "UTC" }""", "days")]
    [InlineData("time-window", """{ "days": "Mon", "from": "2am", "to": "03:00", "timeZone": "UTC" }""", "from")]
    [InlineData("time-window", """{ "days": "Mon", "from": "03:00", "to": "03:00", "timeZone": "UTC" }""", "to")]
    [InlineData("time-window", """{ "days": "Mon", "from": "02:00", "to": "03:00", "timeZone": "Mars/Olympus" }""", "timeZone")]
    [InlineData("freeze-clock", """{ "mode": "fixed", "at": "next tuesday" }""", "at")]
    [InlineData("freeze-clock", """{ "mode": "shift", "shift": "a week" }""", "shift")]
    [InlineData("multipart-response", """{ "parts": [] }""", "parts")]
    [InlineData("multipart-response", """{ "parts": [ { "body": "x" } ], "boundary": "has spaces in it" }""", "boundary")]
    [InlineData("record-replay", """{ "baseUrl": "ftp://nope", "storeName": "r" }""", "baseUrl")]
    [InlineData("idempotency-key", """{ "headerName": "Bad Header" }""", "headerName")]
    [InlineData("weighted-random", """{ "outcomes": [ { "weight": 0, "outcome": "continue" } ] }""", "outcomes")]
    [InlineData("graphql", """{ "operations": [ { "operation": "Get User", "data": "{}" } ] }""", "operations[0].operation")]
    [InlineData("graphql", """{ "operations": [ { "operation": "*", "data": "" , "error": "" } ] }""", "operations[0].data")]
    [InlineData("graphql", """{ "operations": [ { "operation": "*", "data": "{ not json" } ] }""", "operations[0].data")]
    [InlineData("soap-xml", """{ "values": [ { "name": "id", "xpath": "//[" } ] }""", "values[0].xpath")]
    [InlineData("soap-xml", """{ "values": [ { "name": "id", "xpath": "//a" }, { "name": "id", "xpath": "//b" } ] }""", "values[1].name")]
    [InlineData("websocket", """{ "rules": [ { "match": "regex", "pattern": "(", "reply": "x" } ] }""", "rules[0].pattern")]
    [InlineData("websocket", """{ "rules": [ { "match": "equals", "pattern": "", "reply": "x" } ] }""", "rules[0].pattern")]
    [InlineData("grpc", """{ "protoFileId": "0197a0a0-0000-7000-8000-000000000001", "method": "SayHello" }""", "method")]
    [InlineData("oauth-server", """{ "issuerPath": "oauth", "subject": "u" }""", "issuerPath")]
    [InlineData("oauth-server", """{ "issuerPath": "/oauth", "subject": "u", "clients": [ { "clientId": "a", "redirectUris": "javascript:alert(1)" } ] }""", "clients[0].redirectUris")]
    [InlineData("oauth-server", """{ "issuerPath": "/oauth", "subject": "u", "clients": [ { "clientId": "a" }, { "clientId": "a" } ] }""", "clients[1].clientId")]
    [InlineData("set-cookie", """{ "cookies": [ { "name": "bad name", "value": "x" } ] }""", "cookies[0].name")]
    [InlineData("set-cookie", """{ "cookies": [ { "name": "a", "value": "x" } ], "sameSite": "none", "secure": false }""", "secure")]
    [InlineData("set-cookie", """{ "cookies": [ { "name": "a", "value": "x" } ], "path": "account" }""", "path")]
    [InlineData("transform-json", """{ "language": "jmespath", "expression": "foo[", "output": "body" }""", "expression")]
    [InlineData("transform-json", """{ "language": "jmespath", "expression": "a", "output": "vars", "saveAs": "" }""", "saveAs")]
    [InlineData("transform-json", """{ "source": "response", "language": "jmespath", "expression": "a", "output": "body" }""", "source")]
    [InlineData("webhook-signature", """{ "style": "custom", "secret": "s", "payload": "{}", "headerName": "a b", "saveAs": "x" }""", "headerName")]
    public void Invalid_settings_fail_on_the_field(string type, string settings, string field)
    {
        var errors = fixture.CheckOne(type, settings);
        Assert.True(errors.ContainsKey($"{Step}.{field}"), string.Join("; ", errors.Select(e => $"{e.Key}: {string.Join(", ", e.Value)}")));
    }

    [Fact]
    public void Compress_must_follow_the_body_writer()
    {
        var errors = fixture.Check(ValidationFixture.Setup(), ValidationFixture.Step("compress"), ValidationFixture.Body());
        Assert.Contains($"{Step}.type", errors.Keys);
        Assert.Empty(fixture.Check(ValidationFixture.Setup(), ValidationFixture.Body(), ValidationFixture.Step("compress")));
    }

    [Fact]
    public void Protocol_steps_count_as_the_body_writer()
    {
        var errors = fixture.Check(ValidationFixture.Setup(), ValidationFixture.Body(),
            ValidationFixture.Step("graphql", """{ "operations": [ { "operation": "*", "data": "{}" } ] }"""));
        Assert.Contains("branches[0].processors[2].type", errors.Keys);
    }

    [Fact]
    public void GraphQl_vars_name_is_reserved()
    {
        var errors = fixture.Check(ValidationFixture.Setup(),
            ValidationFixture.Step("graphql", """{ "operations": [ { "operation": "*", "data": "{}" } ] }"""),
            ValidationFixture.Step("webhook-signature", """{ "secret": "s", "payload": "{}", "saveAs": "graphql" }"""));
        Assert.Contains("branches[0].processors[2].saveAs", errors.Keys);
    }
}
