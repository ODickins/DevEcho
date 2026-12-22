---
title: How we check a flow
group: Flows
---
# How we check a flow

We check a flow while you edit it, so a mistake shows up next to the field instead of as a failed request later.

## When it runs

- **When you leave a field.** The editor sends the flow as it is to `POST {AdminPath}/api/flows/validate` and shows any problems under their fields.
- **Before saving.** Save runs exactly the same checks. If anything needs fixing, nothing is saved and the problems are shown.
- **Test, Debug, import and the seed file** use the same checks too. An imported flow with problems is skipped and listed with them.

The server is the one place the rules live, so the editor, the API and imports always agree.

## What we check

**Every field, from its form:**

- Required fields have a value. A field you can't see (for example the SMTP host while **Deliver to** is our Inbox) is not required and not checked.
- Numbers are whole numbers within the field's range.
- A choice is one of the listed options; switches are on or off.
- Text that holds `{{ }}` is a template: we compile it and report syntax errors. We don't try to work out what it will print, so a templated URL or number is only checked when a request runs.
- Expressions (Set variables, Paginate's list) compile.
- Header rows have valid header names, each name once, and written values have no line breaks.

**Each processor's own rules.** Anything that would fail or quietly do the wrong thing when a request comes in. A few examples:

| Step | We check |
| --- | --- |
| Webhook, Callback later, Proxy | The URL is a full `http://` or `https://` URL (Proxy's base URL can't be a template). Timeouts and waits are within what we actually use (100 ms to 5 minutes). |
| Post to inbox | Channel and body are filled in; a channel is at most 200 characters. |
| Send email | From, To and Cc are email addresses; the SMTP host is a host name; a sign-in has a username and password. |
| Validate request | The JSON schema or OpenAPI description can be read, and the step checks something. |
| Check response | The OpenAPI description can be read, and the step is the last one in its branch. |
| Auth check | The secret or public key for the chosen signature; users for Basic; a header name and keys for API key. |
| Stateful store | At least one action, each naming a field; **Add to** needs a number. |
| CORS | Origins look like `http://localhost:3000`, with no path. |
| Content-Type fields | A real content type such as `application/json`. These are used as written, so `{{ }}` isn't filled in. |

**The branch as a whole:**

- Response setup is first, and there is only one.
- One body writer per branch.
- Each **Save result as** name is a valid `vars` name, used once, and not a name another step always writes (`auth`, `validation`, `signature`, `rate_limit`).
- A step can't read `vars.x` when `x` is only saved by a later step.
- Store transaction: **Commit** and **Roll back** need a **Begin** earlier in the branch; you can't begin a second transaction while one is open; a **Begin** needs steps after it.
- Conditional response with an ETag from the body comes after the body writer; **Cut the body short** needs a body writer.

## How problems look

`POST {AdminPath}/api/flows/validate` takes the same body as saving a flow and always answers `200`:

```json
{
  "valid": false,
  "errorMessage": "2 fields need fixing.",
  "errors": {
    "branches[0].processors[1].url": ["\"crm.test\" is not a full http:// or https:// URL, e.g. https://api.example.com."],
    "branches[0].processors[2].actions[0].value": ["Add to needs a number, e.g. 1 or -1 (or leave it empty to add 1)."]
  }
}
```

Each key is the path of a field: the branch, the step, the setting, and for rows the row and column. When everything is fine, `valid` is `true`, `errorMessage` is `null` and `errors` is empty.

Saving (`POST` and `PUT {AdminPath}/api/flows`), **Test** and **Debug** answer `400` with the same `errors` and `errorMessage` when something needs fixing.

## Adding rules to a processor

Each processor has a validator in `DevEcho.Server/Processing/Validation/Validators`. Validators in the server project are registered automatically; one in another project is registered with `services.AddSingleton<IProcessorValidator, MyValidator>()`.

1. Describe the form well in `Fields`: `Required`, `Min` / `Max`, `Options` and `VisibleWhen` give you the generic checks for free, and the editor shows them too.
2. Read the processor's `ExecuteAsync` and add a rule for anything that would throw or misbehave with bad settings.

```csharp
public sealed class WebhookValidator : IProcessorValidator
{
    public string Type => WebhookProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (!s.IsEmpty("url"))
        {
            s.HttpUrl("url"); // skipped when the URL is a template
        }

        if (s.Number("timeoutMs") is < 100 or > 300_000)
        {
            s.Error("timeoutMs", "Use a timeout between 100 and 300000 ms.");
        }
    }
}
```

`SettingsScope` knows the step's path, so you only name the setting. It has helpers for the common checks (`Required`, `WholeNumber`, `OneOf`, `HttpUrl`, `HostName`, `HeaderName`, `MediaType`, `Json`, `JsonSchema`, `OpenApi`, `Regex`, `Identifier`, `Date`, `Literal` for settings used as written), `Rows("key")` to check each row, `UniqueInRows` and `NotMoreThan` for rules across fields. `StepContext` gives the other steps in the branch (`Earlier`, `Later`) for rules about order. The first message for a field wins, so a field that is already wrong doesn't get a second message.

Keep messages short and say what to do: *"Use a timeout between 100 and 300000 ms."*, not *"Invalid value."*
