namespace DevEcho.Tests;

/// <summary>
/// Each processor's save-time rules: one or more settings that pass and settings that fail, with the field the error lands on.
/// Every case is a branch of Response setup followed by the step, so the step is processors[1].
/// </summary>
[Collection(ValidationCollection.Name)]
public sealed class ProcessorValidatorTests(ValidationFixture fixture)
{
    private const string Step = "branches[0].processors[1]";

    [Theory]
    [InlineData("response-setup", """{ "statusCode": 201, "headers": [ { "name": "X-Id", "value": "{{ guid }}" }, { "name": "Content-Type", "value": "application/json" } ] }""")]
    [InlineData("scriban-body", """{ "template": "{{ request.path }}", "contentType": "text/plain; charset=utf-8" }""")]
    [InlineData("scriban-body", """{ "template": "hi", "contentType": "" }""")]
    [InlineData("delay", """{ "milliseconds": 500, "randomMarginPercent": 20 }""")]
    [InlineData("file-download", """{ "fileId": "0197a0a0-0000-7000-8000-000000000001", "disposition": "inline", "fileName": "{{ request.route.id }}.pdf" }""")]
    [InlineData("proxy", """{ "baseUrl": "https://api.example.com", "pathMode": "same", "timeoutMs": 5000, "dropHeaders": "Host, Cookie" }""")]
    [InlineData("webhook", """{ "method": "POST", "url": "https://crm.test/contacts/{{ request.route.id }}", "saveAs": "crm", "timeoutMs": 1000 }""")]
    [InlineData("callback-later", """{ "url": "{{ request.json.callbackUrl }}", "delayMs": 1000, "retries": 3 }""")]
    [InlineData("callback-later", """{ "url": "https://partner.test/receipts", "delayMs": 1000, "retries": "5" }""")]
    [InlineData("send-email", """{ "deliverTo": "inbox", "from": "Dev <dev@localhost>", "to": "a@b.test, c@d.test", "host": "not a host" }""")]
    [InlineData("send-email", """{ "deliverTo": "smtp", "host": "smtp.example.com", "port": 587, "from": "a@b.test", "to": "{{ request.json.to }}", "auth": true, "username": "u", "password": "{{ env.SMTP_PASSWORD }}" }""")]
    [InlineData("validate-request", """{ "mode": "jsonSchema", "schema": "{ \"type\": \"object\" }" }""")]
    [InlineData("validate-request", """{ "mode": "jsonSchema", "requiredHeaders": "X-Api-Key", "onFailure": "422" }""")]
    [InlineData("validate-request", """{ "mode": "headers", "requiredHeaders": "Authorization, Content-Type" }""")]
    [InlineData("validate-request", """{ "mode": "openApi", "openApi": "openapi: 3.0.0\npaths:\n  /a:\n    get: {}\n" }""")]
    [InlineData("fault-injection", """{ "when": "always", "fault": "error", "status": "503", "retryAfter": "30", "chance": 150 }""")]
    [InlineData("store", """{ "storeName": "orders", "key": "{{ request.route.id }}", "forgetAfter": "", "actions": [ { "action": "increment", "field": "count", "value": "" } ] }""")]
    [InlineData("set-variables", """{ "variables": [ { "name": "id", "value": "guid" }, { "name": "", "value": "" } ] }""")]
    [InlineData("rate-limit", """{ "limit": 5, "windowSeconds": 60, "body": "{ \"error\": \"slow down\" }" }""")]
    [InlineData("sequence", """{ "mode": "cycle", "responses": [ { "status": "202", "contentType": "application/json", "body": "{}" }, { "status": "{{ 200 }}", "body": "done" } ] }""")]
    [InlineData("fake-data", """{ "shape": "list", "countMode": "range", "min": 1, "max": 3, "values": [ { "name": "email", "kind": "internet.email" }, { "name": "old", "kind": "fullName" } ] }""")]
    [InlineData("auth-check", """{ "mode": "jwt", "signing": "hs256", "secret": "s3cret" }""")]
    [InlineData("auth-check", """{ "mode": "basic", "users": [ { "username": "dev", "password": "dev" } ] }""")]
    [InlineData("auth-check", """{ "mode": "apiKey", "headerName": "X-ApiKey", "apiKeys": "a, b" }""")]
    [InlineData("cors", """{ "allowedOrigins": "http://localhost:3000, https://app.test", "allowedMethods": "GET, POST", "allowedHeaders": "*", "exposeHeaders": "X-Request-Id" }""")]
    [InlineData("static-file", """{ "path": "users/{{ request.route.id }}.json", "contentType": "" }""")]
    [InlineData("paginate", """{ "source": "vars.items", "style": "offset", "offsetParam": "skip", "limitParam": "take", "defaultSize": 10, "maxSize": 50 }""")]
    [InlineData("issue-token", """{ "secret": "s3cret", "claims": [ { "name": "role", "value": "admin" }, { "name": "", "value": "" } ] }""")]
    [InlineData("verify-signature", """{ "style": "custom", "secret": "s", "headerName": "X-Sig", "prefix": "sha256=" }""")]
    [InlineData("slow-stream", """{ "template": "{{ guid }}", "chunkSize": 16, "delayMs": 10 }""")]
    [InlineData("server-sent-events", """{ "events": [ { "event": "ping", "data": "", "delayMs": 10 } ], "repeat": 2, "retryMs": 1000 }""")]
    [InlineData("conditional-response", """{ "etag": "template", "etagTemplate": "{{ vars.version }}", "lastModified": "{{ date.now }}" }""")]
    [InlineData("conditional-response", """{ "etag": "none", "lastModified": "2025-01-31T10:00:00Z" }""")]
    [InlineData("redirect", """{ "status": "301", "location": "/orders/{{ request.route.id }}" }""")]
    [InlineData("redirect", """{ "status": 308, "location": "https://example.com/next?x=1" }""")]
    [InlineData("capture-upload", """{ "bucket": "uploads", "what": "body", "fileName": "{{ request.route.name }}" }""")]
    [InlineData("expectations", """{ "name": "sms-sent", "value": "{{ request.json.to }}" }""")]
    [InlineData("store-transaction", """{ "action": "begin", "atEnd": "commitUnlessFailed" }""")]
    public void Valid_settings_pass(string type, string settings)
    {
        var errors = type switch
        {
            // Response setup is the first step itself.
            "response-setup" => fixture.Check(ValidationFixture.Step(type, settings)),
            // A lone Begin has nothing after it; give it a step to cover.
            "store-transaction" => fixture.Check(ValidationFixture.Setup(), ValidationFixture.Step(type, settings), ValidationFixture.Body()),
            _ => fixture.CheckOne(type, settings),
        };

        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(e => $"{e.Key}: {string.Join(" ", e.Value)}")));
    }

    [Theory]
    [InlineData("response-setup", """{ "statusCode": 99 }""", "statusCode")]
    [InlineData("response-setup", """{ "statusCode": "{{ 200 }}" }""", "statusCode")]
    [InlineData("response-setup", """{ "headers": [ { "name": "Bad Header", "value": "x" } ] }""", "headers[0].name")]
    [InlineData("response-setup", """{ "headers": [ { "name": "Content-Length", "value": "10" } ] }""", "headers[0].name")]
    [InlineData("response-setup", """{ "headers": [ { "name": "Content-Type", "value": "json" } ] }""", "headers[0].value")]
    [InlineData("response-setup", """{ "headers": [ { "name": "X-A", "value": "1" }, { "name": "x-a", "value": "2" } ] }""", "headers[1].name")]
    [InlineData("response-setup", """{ "headers": [ { "name": "X-A", "value": "{{ if }}" } ] }""", "headers[0].value")]
    [InlineData("response-setup", """{ "headers": [ { "name": "", "value": "orphan" } ] }""", "headers[0].name")]
    [InlineData("scriban-body", """{ "template": "{{ if }}" }""", "template")]
    [InlineData("scriban-body", """{ "template": "x", "contentType": "json" }""", "contentType")]
    [InlineData("scriban-body", """{ "template": "x", "contentType": "{{ vars.type }}" }""", "contentType")]
    [InlineData("scriban-body", """{ "template": 42 }""", "template")]
    [InlineData("delay", """{ "milliseconds": 400000 }""", "milliseconds")]
    [InlineData("delay", """{ "milliseconds": 250000, "randomMarginPercent": 50 }""", "randomMarginPercent")]
    [InlineData("delay", """{ "milliseconds": 1.5 }""", "milliseconds")]
    [InlineData("file-download", """{ }""", "fileId")]
    [InlineData("file-download", """{ "fileId": "report.pdf" }""", "fileId")]
    [InlineData("file-download", """{ "fileId": "00000000-0000-0000-0000-000000000000" }""", "fileId")]
    [InlineData("file-download", """{ "fileId": "0197a0a0-0000-7000-8000-000000000001", "disposition": "download" }""", "disposition")]
    [InlineData("proxy", """{ "baseUrl": "" }""", "baseUrl")]
    [InlineData("proxy", """{ "baseUrl": "ftp://files.test" }""", "baseUrl")]
    [InlineData("proxy", """{ "baseUrl": "{{ vars.upstream }}" }""", "baseUrl")]
    [InlineData("proxy", """{ "baseUrl": "https://api.test", "timeoutMs": 50 }""", "timeoutMs")]
    [InlineData("proxy", """{ "baseUrl": "https://api.test", "pathMode": "rewrite", "path": "" }""", "path")]
    [InlineData("proxy", """{ "baseUrl": "https://api.test", "dropHeaders": "Host, Bad Header" }""", "dropHeaders")]
    [InlineData("webhook", """{ "url": "https://" }""", "url")]
    [InlineData("webhook", """{ "url": "crm.test/contacts" }""", "url")]
    [InlineData("webhook", """{ "url": "https://crm.test/{{ if }}" }""", "url")]
    [InlineData("webhook", """{ "url": "https://crm.test", "timeoutMs": 400000 }""", "timeoutMs")]
    [InlineData("webhook", """{ "url": "https://crm.test", "waitForResponse": "yes" }""", "waitForResponse")]
    [InlineData("webhook", """{ "url": "https://crm.test", "method": "FETCH" }""", "method")]
    [InlineData("webhook", """{ "url": "https://crm.test", "saveAs": "my-hook" }""", "saveAs")]
    [InlineData("callback-later", """{ "url": "" }""", "url")]
    [InlineData("callback-later", """{ "url": "https://partner.test", "delayMs": 3000000 }""", "delayMs")]
    [InlineData("callback-later", """{ "url": "https://partner.test", "retries": "4" }""", "retries")]
    [InlineData("send-email", """{ "deliverTo": "inbox", "from": "a@b.test", "to": "not an address" }""", "to")]
    [InlineData("send-email", """{ "deliverTo": "inbox", "from": "", "to": "a@b.test" }""", "from")]
    [InlineData("send-email", """{ "deliverTo": "smtp", "host": "http://smtp.test", "from": "a@b.test", "to": "a@b.test" }""", "host")]
    [InlineData("send-email", """{ "deliverTo": "smtp", "host": "smtp.test", "from": "a@b.test", "to": "a@b.test", "auth": true, "password": "p" }""", "username")]
    [InlineData("send-email", """{ "deliverTo": "smtp", "host": "smtp.test", "from": "a@b.test", "to": "a@b.test", "timeoutMs": 500 }""", "timeoutMs")]
    [InlineData("validate-request", """{ "mode": "jsonSchema", "schema": "{" }""", "schema")]
    [InlineData("validate-request", """{ "mode": "jsonSchema", "schema": "" }""", "schema")]
    [InlineData("validate-request", """{ "mode": "openApi", "openApi": "openapi: 3.0.0\ninfo: {}\n" }""", "openApi")]
    [InlineData("validate-request", """{ "mode": "headers", "requiredHeaders": "" }""", "requiredHeaders")]
    [InlineData("validate-request", """{ "mode": "headers", "requiredHeaders": "Bad Header" }""", "requiredHeaders")]
    [InlineData("validate-request", """{ "mode": "jsonSchema", "requiredHeaders": "X-A", "onFailure": "stop", "failureStatus": 200 }""", "failureStatus")]
    [InlineData("fault-injection", """{ "when": "random", "chance": 150 }""", "chance")]
    [InlineData("fault-injection", """{ "when": "always", "fault": "error", "status": "418" }""", "status")]
    [InlineData("fault-injection", """{ "when": "always", "fault": "error", "retryAfter": "soon" }""", "retryAfter")]
    [InlineData("fault-injection", """{ "when": "always", "fault": "truncate" }""", "fault")]
    [InlineData("store", """{ "storeName": "orders", "key": "k", "actions": [] }""", "actions")]
    [InlineData("store", """{ "storeName": "orders", "key": "", "actions": [ { "action": "set", "field": "a", "value": "1" } ] }""", "key")]
    [InlineData("store", """{ "storeName": "{{ vars.store }}", "key": "k", "actions": [ { "action": "set", "field": "a", "value": "1" } ] }""", "storeName")]
    [InlineData("store", """{ "storeName": "orders", "key": "k", "actions": [ { "action": "increment", "field": "a", "value": "lots" } ] }""", "actions[0].value")]
    [InlineData("store", """{ "storeName": "orders", "key": "k", "actions": [ { "action": "set", "field": "", "value": "1" } ] }""", "actions[0].field")]
    [InlineData("store", """{ "storeName": "orders", "key": "k", "actions": [ { "action": "rename", "field": "a" } ] }""", "actions[0].action")]
    [InlineData("store", """{ "storeName": "orders", "key": "k", "forgetAfter": "02:00:00", "actions": [ { "action": "set", "field": "a" } ] }""", "forgetAfter")]
    [InlineData("set-variables", """{ "variables": [ { "name": "my-var", "value": "1" } ] }""", "variables[0].name")]
    [InlineData("set-variables", """{ "variables": [ { "name": "a", "value": "1" }, { "name": "a", "value": "2" } ] }""", "variables[1].name")]
    [InlineData("set-variables", """{ "variables": [ { "name": "a", "value": "1 +" } ] }""", "variables[0].value")]
    [InlineData("set-variables", """{ "variables": [ { "name": "", "value": "1" } ] }""", "variables[0].name")]
    [InlineData("rate-limit", """{ "limit": 0 }""", "limit")]
    [InlineData("rate-limit", """{ "body": "slow down" }""", "body")]
    [InlineData("sequence", """{ "responses": [] }""", "responses")]
    [InlineData("sequence", """{ "responses": [ { "status": "99", "body": "x" } ] }""", "responses[0].status")]
    [InlineData("sequence", """{ "responses": [ { "status": 200, "body": "x" } ] }""", "responses[0].status")]
    [InlineData("sequence", """{ "responses": [ { "status": "200", "contentType": "json", "body": "x" } ] }""", "responses[0].contentType")]
    [InlineData("fake-data", """{ "values": [ { "name": "x", "kind": "nope.nothing" } ] }""", "values[0].kind")]
    [InlineData("fake-data", """{ "values": [ { "name": "x", "kind": "internet.email" }, { "name": "x", "kind": "internet.email" } ] }""", "values[1].name")]
    [InlineData("fake-data", """{ "values": [ { "name": "", "kind": "internet.email" } ] }""", "values[0].name")]
    [InlineData("fake-data", """{ "shape": "list", "countMode": "range", "min": 9, "max": 3, "values": [] }""", "min")]
    [InlineData("fake-data", """{ "shape": "list", "countMode": "fixed", "count": 5000, "values": [] }""", "count")]
    [InlineData("auth-check", """{ "mode": "jwt", "signing": "hs256" }""", "secret")]
    [InlineData("auth-check", """{ "mode": "jwt", "signing": "rs256", "publicKey": "-----BEGIN PUBLIC KEY-----\nnope\n-----END PUBLIC KEY-----" }""", "publicKey")]
    [InlineData("auth-check", """{ "mode": "jwt", "signing": "none", "issuer": "{{ vars.iss }}" }""", "issuer")]
    [InlineData("auth-check", """{ "mode": "basic", "users": [] }""", "users")]
    [InlineData("auth-check", """{ "mode": "basic", "users": [ { "username": "a", "password": "1" }, { "username": "a", "password": "2" } ] }""", "users[1].username")]
    [InlineData("auth-check", """{ "mode": "apiKey", "headerName": "X Api Key", "apiKeys": "1" }""", "headerName")]
    [InlineData("auth-check", """{ "mode": "apiKey", "headerName": "X-ApiKey", "apiKeys": "" }""", "apiKeys")]
    [InlineData("cors", """{ "allowedOrigins": "http://localhost:3000/" }""", "allowedOrigins")]
    [InlineData("cors", """{ "allowedOrigins": "localhost" }""", "allowedOrigins")]
    [InlineData("cors", """{ "allowedOrigins": "" }""", "allowedOrigins")]
    [InlineData("cors", """{ "allowedMethods": "GET, P OST" }""", "allowedMethods")]
    [InlineData("static-file", """{ "path": "../secrets.json" }""", "path")]
    [InlineData("static-file", """{ "path": "" }""", "path")]
    [InlineData("static-file", """{ "path": "a.json", "contentType": "text" }""", "contentType")]
    [InlineData("paginate", """{ "source": "" }""", "source")]
    [InlineData("paginate", """{ "source": "vars.items |" }""", "source")]
    [InlineData("paginate", """{ "source": "vars.items", "style": "page", "pageParam": "p", "sizeParam": "p" }""", "sizeParam")]
    [InlineData("paginate", """{ "source": "vars.items", "style": "page", "pageParam": "my page" }""", "pageParam")]
    [InlineData("paginate", """{ "source": "vars.items", "defaultSize": 200, "maxSize": 100 }""", "defaultSize")]
    [InlineData("issue-token", """{ "secret": "" }""", "secret")]
    [InlineData("issue-token", """{ "secret": "s", "claims": [ { "name": "role", "value": "a" }, { "name": "role", "value": "b" } ] }""", "claims[1].name")]
    [InlineData("issue-token", """{ "secret": "s", "expiresInSeconds": 0 }""", "expiresInSeconds")]
    [InlineData("verify-signature", """{ "style": "github" }""", "secret")]
    [InlineData("verify-signature", """{ "style": "custom", "secret": "s", "headerName": "X Sig" }""", "headerName")]
    [InlineData("verify-signature", """{ "style": "github", "secret": "s", "onFailure": "stop", "failureStatus": 302 }""", "failureStatus")]
    [InlineData("slow-stream", """{ "template": "x", "chunkSize": 0 }""", "chunkSize")]
    [InlineData("slow-stream", """{ "template": "x", "contentType": "stream" }""", "contentType")]
    [InlineData("server-sent-events", """{ "events": [] }""", "events")]
    [InlineData("server-sent-events", """{ "events": [ { "event": "", "data": "", "delayMs": 0 } ] }""", "events")]
    [InlineData("server-sent-events", """{ "events": [ { "data": "x", "delayMs": -1 } ] }""", "events[0].delayMs")]
    [InlineData("conditional-response", """{ "etag": "template", "etagTemplate": "" }""", "etagTemplate")]
    [InlineData("conditional-response", """{ "etag": "none", "lastModified": "yesterday" }""", "lastModified")]
    [InlineData("redirect", """{ "location": "" }""", "location")]
    [InlineData("redirect", """{ "location": "/a b" }""", "location")]
    [InlineData("redirect", """{ "status": "300", "location": "/a" }""", "status")]
    [InlineData("capture-upload", """{ "bucket": "" }""", "bucket")]
    [InlineData("capture-upload", """{ "bucket": "{{ request.route.id }}" }""", "bucket")]
    [InlineData("expectations", """{ "name": "" }""", "name")]
    [InlineData("expectations", """{ "name": "sms/sent" }""", "name")]
    [InlineData("store-transaction", """{ "action": "commit" }""", "action")]
    [InlineData("store-transaction", """{ "action": "begin" }""", "action")]
    [InlineData("store-transaction", """{ "action": "explode" }""", "action")]
    public void Invalid_settings_fail_on_the_field(string type, string settings, string field)
    {
        var step = type == "response-setup" ? "branches[0].processors[0]" : Step;
        var errors = type == "response-setup" ? fixture.Check(ValidationFixture.Step(type, settings)) : fixture.CheckOne(type, settings);
        Assert.True(errors.ContainsKey($"{step}.{field}"),
            $"Expected an error on {field}; got: {string.Join("; ", errors.Select(e => $"{e.Key}: {string.Join(" ", e.Value)}"))}");
        Assert.All(errors[$"{step}.{field}"], message => Assert.DoesNotContain("DevEcho", message));
    }

    [Fact]
    public void Capture_upload_bucket_is_at_most_100_characters()
    {
        var errors = fixture.CheckOne("capture-upload", $$"""{ "bucket": "{{new string('b', 101)}}" }""");
        Assert.Contains("100 characters", Assert.Single(errors[$"{Step}.bucket"]));
    }

    [Fact]
    public void Hidden_fields_are_not_required_or_checked()
    {
        // Basic auth: the JWT secret (signing=hs256 by default) is hidden, because signing itself only shows for JWT.
        Assert.Empty(fixture.CheckOne("auth-check", """{ "mode": "basic", "signing": "hs256", "users": [ { "username": "dev", "password": "dev" } ] }"""));

        // Our Inbox: the SMTP host and port are hidden, so a bad one doesn't matter.
        Assert.Empty(fixture.CheckOne("send-email", """{ "deliverTo": "inbox", "host": "", "port": 0, "from": "a@b.test", "to": "a@b.test" }"""));
    }

    [Fact]
    public void Missing_settings_use_the_processor_defaults()
    {
        // No deliverTo: older steps send through SMTP (the settings default), so the host is checked.
        var errors = fixture.CheckOne("send-email", """{ "host": "bad host name", "from": "a@b.test", "to": "a@b.test" }""");
        Assert.True(errors.ContainsKey($"{Step}.host"));

        // No pageParam: the processor uses "page", which is fine.
        Assert.Empty(fixture.CheckOne("paginate", """{ "source": "vars.items" }"""));
    }

    [Fact]
    public void Messages_are_plain_and_say_what_to_do()
    {
        var errors = fixture.CheckOne("webhook", """{ "url": "ftp://files.test" }""");
        Assert.Equal("\"ftp://files.test\" is not a full http:// or https:// URL, e.g. https://api.example.com.", Assert.Single(errors[$"{Step}.url"]));

        errors = fixture.CheckOne("delay", """{ "milliseconds": 400000 }""");
        Assert.Equal("We wait at most 300000 ms (5 minutes). Use 300000 or less.", Assert.Single(errors[$"{Step}.milliseconds"]));
    }
}
