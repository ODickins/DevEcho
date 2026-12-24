---
title: Checks
group: Processors
---
# Checks

## Validate request
Checks the body against a **JSON schema**, an **OpenAPI** description (JSON or YAML; the operation is found by method and path), or just **required headers**. On failure it either stops and answers with the **Failure status code** you pick (any 4xx or 5xx, 400 by default), or carries on and saves the problems in `vars.validation`. The failure body can list them with `{{ validation.errors | to_json }}`.

To write a schema quickly, press **Build from a sample** above the Schema box. Paste a JSON body your API should accept, or press **Use last request** to take the body of the latest request this flow received. We work out the types (string, integer, number, boolean), nested objects, array items and common string formats such as dates, emails and UUIDs, and mark every field in the sample as required (switch that off if you like). Edit the result in the schema editor afterwards.

## Check response
Mocks drift: someone edits a body, the real API gains a required field, and nobody notices until the app meets the real thing. Check response holds the answer that's about to go out against an **OpenAPI** spec (3.x or Swagger 2.0, JSON or YAML) and tells you when they differ. It checks:

- **the status code**: the spec lists it, as itself, as a range such as `4XX`, or as `default`
- **headers** the spec requires, and the type of the ones it describes
- **the content type**
- **the JSON body**: required properties, types, enums, formats, lengths, patterns. For XML we only check that it's well-formed.

Paste the spec under **OpenAPI description**. We find the operation by the request's method and path. If the flow's path starts with something the spec doesn't have, and it isn't in the spec's server addresses either, put that in **Path prefix**. If you [import a spec](/guides/openapi-import), switch on **Check answers against the spec** and every flow gets this step with just its own part of the spec.

It goes at the **end of the branch**, and runs even when an earlier step has already answered, so an Auth check's 401 is checked too. A branch where a step failed isn't checked: that's already an error in History.

**When they differ** decides what happens:

- **Send the answer, flag it in History**: your app gets the answer as usual. In History the request is tagged `spec mismatch`, and its page lists what's wrong. Click the tag to see every request that has it. The answer also gets an `X-DevEcho-Spec-Mismatch` header with the first problem, unless diagnostic headers are off.
- **Answer 500 with what's wrong**: for test runs, where a mock that doesn't match should fail loudly.

Use **Test** to try it before you save: the result says so above the body.

Things to know:

- References to other files or addresses are never fetched. We accept anything in their place, and the step's note names them. Bundle the spec into one file to check those too.
- Extra properties are fine unless the spec says `additionalProperties: false`, as JSON Schema has it.
- Bodies over 2 MB aren't looked into. The spec itself can be up to 5 MB.
- Broken answers (Fault injection), WebSockets and CORS preflights aren't checked.

## Auth check
- **Bearer JWT**: checks the signature with a shared secret (HS256) or an RSA public key (RS256), plus issuer, audience and expiry. The claims are saved in `vars.auth`.
- **Basic auth**: a list of usernames and passwords. Passwords are stored encrypted, like other secrets.
- **API key header**: a header and the keys it accepts.

It returns 401 when the check fails, or carries on and saves the result.

## Identity check
Accepts only Bearer tokens issued by one of the mock identity providers on the **Identity** page, and can require more of the person:

- **Identity provider**: the provider's slug, such as `entra`. Under the step, click a provider, then click its groups, roles, scopes and audiences to require them.
- **Audience**: the app the token must be for (client ID or identifier URI). Empty accepts any.
- **Groups**, **Roles**, **Scopes**: comma separated. Groups can be names even when the token carries ids (Entra ID) or paths (Keycloak). Roles include Keycloak realm and client roles; scopes read `scp`, `scope` and `permissions`.
- **Match**: at least one from each list, or every one.
- **Claims**: claims that must be there, optionally with a value (a list claim passes when it contains it).

A missing, expired or foreign token gets 401; a good token without what's needed gets 403 with the reason (for example `Missing group: App Admins`). Choose **Carry on** to decide in later branches or steps instead: `vars.identity` holds `ok`, `status`, `error`, `name`, `username`, `subject`, `object_id`, `groups` (as names), `roles`, `scopes` and every `claims` value.

Get a token to test with from the provider's **Try sign-in**, or from its token endpoint with `grant_type=password` (any password).

## Verify signature
Checks that a webhook really came from who it says, the way the sender signs it: an HMAC of the raw body with a shared secret.

- **GitHub** reads `X-Hub-Signature-256: sha256=<hex>`.
- **Stripe** reads `Stripe-Signature: t=<time>,v1=<hex>`, signs `<time>.<body>`, and rejects signatures older than **Reject if older than** (300 seconds by default).
- **Custom** lets you pick the header, the algorithm (SHA-256, SHA-1, SHA-512), hex or base64, and a prefix such as `sha256=`.

On failure it either stops with the **Failure status code** you choose (401 by default) and `{ "error": "Invalid signature", "detail": "..." }`, or carries on and saves `vars.signature` (`ok`, `header`, `error`). The secret is stored encrypted.

## Conditional response
Put it **after the body writer**. It sends an `ETag` (worked out from the body, or from a template) and, optionally, `Last-Modified`.

- A GET or HEAD with a matching `If-None-Match`, or an `If-Modified-Since` no older than Last-Modified, gets **304 Not Modified** with no body.
- Turn on **Check If-Match on writes** and a PUT, PATCH or DELETE with an `If-Match` that doesn't match the current ETag gets **412 Precondition Failed**, like optimistic locking.

To change the ETag when data changes, use a template such as `{{ store.orders[request.route.id].version }}`.

## Idempotency key

Makes a POST safe to retry. The first request with a given `Idempotency-Key` header runs as normal and we remember its response. A repeat gets the same response again with `Idempotent-Replayed: true`, or `409 Conflict` if you pick that. With **Check the body matches** on, a repeat with a different body gets `422`. A repeat that arrives while the first is still running gets `409`. No key carries on, or answers `400` if you ask. If the first request fails (a 5xx or a crash), we forget the key so the caller can retry. Later steps read `vars.idempotency.key` and `vars.idempotency.replayed`.

## Weighted random

Picks what happens next by weight, to mock a flaky upstream: for example weight 90 carry on, 8 answer 503, 2 hang. Each row's outcome can be carry on, answer with a status and body, wait then carry on, drop the connection, or hang until the caller gives up. Weights don't need to add up to 100. Later steps read `vars.<name>.row`, `.outcome` and `.roll`.

## Rate limit
Allows N requests per window for each key (by default the API key, or the caller's IP), then returns 429 with Retry-After and X-RateLimit-* headers.

## CORS
Adds the CORS headers and answers browser preflight (OPTIONS) requests, so a web app on another port can call the mock. You don't need an OPTIONS flow: a preflight finds the flow for the method it asks about.

## Fault injection
Makes some requests fail: at random (a %), every Nth request, or always. The failure can be an error status with a body, a hang, a dropped connection, or a body cut off halfway. The rest of the branch is skipped.

### Hang time

When Fault injection hangs, **Then close after (seconds)** closes the connection after that many seconds instead of holding it for 5 minutes. Use it to test a client timeout that's shorter or longer than the hang.
