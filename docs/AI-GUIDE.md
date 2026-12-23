# DevEcho guide for AI coding agents

This guide is for an AI coding agent (Claude Code, Copilot, Cursor and the like) that is asked to **stand DevEcho in for a real upstream API or mail server**, write the mock behaviour as DevEcho **flows**, and wire it into a **.NET Aspire AppHost** so the other services call DevEcho instead of the real thing.

Everything here matches the server code. Every JSON flow in this file and in [`docs/examples/aspire-payments-mock`](examples/aspire-payments-mock) passes `POST /admin/api/flows/validate`. Re-check anything you write the same way (see [Validate before you hand it over](#validate-before-you-hand-it-over)).

**Contents**

1. [What DevEcho is](#what-devecho-is)
2. [The flow model](#the-flow-model)
3. [Flow JSON (the seed and export format)](#flow-json-the-seed-and-export-format)
4. [Rules every flow must follow](#rules-every-flow-must-follow)
5. [Templates (Scriban)](#templates-scriban)
6. [Processor reference](#processor-reference)
7. [Validate before you hand it over](#validate-before-you-hand-it-over)
8. [Wire it into .NET Aspire](#wire-it-into-net-aspire)
9. [Assert what happened from tests](#assert-what-happened-from-tests)
10. [Worked example: payments provider and email API](#worked-example-payments-provider-and-email-api)
11. [Example prompts](#example-prompts)
12. [Common mistakes](#common-mistakes)

## What DevEcho is

DevEcho is a mock server that runs in a dev environment (one Docker image, `ghcr.io/odickins/devecho`). It answers **any HTTP request on any path** with behaviour you define as flows, records every request in History, and runs an SMTP server whose mail lands in an Inbox page.

| Port in the container | What it is |
| --- | --- |
| `8080` | HTTP. Mocks answer on every path. The admin UI and the management API live under the admin path, `/admin` by default (`DevEcho__AdminPath`). |
| `2525` | SMTP. Accepts any sender and recipient, never relays. Messages show on the Inbox page and in `GET /admin/api/mail`. |
| `8888` | Optional Fiddler-style HTTP forward proxy (not needed for mocking). |

Useful admin endpoints (all under the admin path):

| Endpoint | Use |
| --- | --- |
| `GET /admin/api/processors` | Every processor type with its settings, defaults, options and which are required. The source of truth for `settings`. |
| `POST /admin/api/flows/validate` | Checks one flow (body = one flow object). Always `200` with `{ valid, errorMessage, errors }`. |
| `POST /admin/api/flows/test` | Sends a request you describe through the server like a real one, to the flow you pass and no other (`flowId` is its saved version, if it has one). Side effects happen, and it is recorded in history (`historyId`). `usualFlowName` names the flow that answers such a request when it doesn't ask for this one, if that is another flow. |
| `POST /admin/api/flows/import?onConflict=replace` | Loads a JSON array of flows into a running server (`skip` by default). Add `&group=Name` to put them all in one group (made if missing); only flows already in it count as existing then. |
| `POST /admin/api/openapi/import` | Makes flows with fake answers from an OpenAPI spec: `{ "text": "<spec>", "endpoints": ["GET /pets/{petId}"], "pathPrefix": "/api", "group": "Pets", "onConflict": "skip" }`. Leave out `endpoints` for all of them. A quick start when the upstream has a spec. |
| `POST /admin/api/flows/export` | Exports flows in the seed format: all of them, or `{ "ids": [...] }`, or `{ "groupId": "..." }`. |
| `GET /admin/api/flow-groups` | Groups, with their `id`, `enabled` and number of `flows`. `POST` makes one (`{ "name": "Payments" }`), `PATCH .../{id}` with `{ "enabled": false }` or `{ "name": "..." }` changes one, and `DELETE .../{id}` removes it but keeps its flows. |
| `GET /admin/api/flows/{id}/versions` | What the flow looked like before each change, newest first: `{ items: [{ id, replacedAt, replacedBy, summary }], limit }`. `GET .../versions/{versionId}/changes` lists what differs from the flow as it is now (or from another version, with `?to=`). `POST .../versions/{versionId}/restore` goes back to it. `DELETE .../versions/{versionId}` or `.../versions` removes one or all. |
| `POST /admin/api/flows/group` | Moves flows into a group: `{ "ids": [...], "group": "Payments" }`. An empty `group` takes them out. |
| `GET /admin/health/startup` | Reports `Degraded` with the rejected flows when the seed file had problems. |
| `GET /admin/api/expectations/{name}/verify?times=N` | Call-count assertions (`200` or `417`). |
| `GET /admin/api/mail?search=...&field=recipient` | Mail the SMTP inbox caught. Pages like history: `page`, `take` and `upToId`. |
| `GET /admin/api/messages?channel=...&search=...` | Messages flows posted to the Inbox (`post-to-inbox`, or `publish-message` with `deliverTo` `inbox`). `GET /admin/api/messages/{id}` has the full `body` and `details`. Pages like history. |
| `GET /admin/api/stores?name=...` | What stores hold now. `POST` (add) or `PUT` (replace) `/admin/api/stores/entry` with `{ "storeName", "key", "data": { } }` sets up a record before a test; `DELETE /admin/api/stores?name=...` resets a store. |
| `GET /admin/api/history` | Recorded requests, newest first. `?page=2&take=25` gives a numbered page with the `total`; add `upToId` (the newest id you saw) so pages hold still while requests arrive. Or walk back with `beforeId` from `nextBeforeId`. |
| `GET /admin/api/history/{id}/flow` | A flow made from a recorded request (`?unmatched=true` on the list finds those no flow answered). Nothing is saved: send `flow` from the answer to `POST /admin/api/flows`. `?anyId=true` turns ids in the path into route values; `?copyAnswer=true` copies the recorded answer when a flow gave one. Secrets are left out of the path and example request, and named in `hiddenInRequest`. |
| `GET /admin/api/identity/providers` | Mock identity providers; each answers at `/admin/idp/<slug>`. |

## The flow model

- A **flow** matches on **method + path only**. Methods: `GET`, `POST`, `PUT`, `PATCH`, `DELETE`, `HEAD`, `OPTIONS`, `QUERY`, and `ANY` (also written `*`). Paths are ASP.NET-style route templates: `/v1/orders/{id}` puts `42` in `request.route.id`; `/files/{**rest}` catches everything below `/files/`.
- When two flows match the same request, the higher `priority` number wins.
- A request can ask for the flows of one group with `X-DevEcho-Group-Name: Payments`, or for one flow with `X-DevEcho-Flow-Id: <id>` (which wins over the group). No other flow answers then: if the one asked for is missing, off or doesn't match, the answer is a 404 whose `message` and `X-DevEcho-Error` header say why. Ids change when flows are imported, so prefer group names in shared setups.
- A flow has an ordered list of **branches**. The first **enabled** branch whose **conditions all pass** answers the request.
- Every flow ends with exactly one **Catch-all** branch: no conditions, always last, answers whatever the branches above it didn't. If you leave it out, DevEcho adds one that answers `200` with an empty body. Switch it off (`"enabled": false`) only if unmatched requests should fall through to another flow.
- A branch runs its **processors** in order. The first is always **Response setup** (status code and headers). Each later step can write the body, check the request, call out, wait, or save values for later steps.
- A check that fails (Validate request, Auth check, Identity check, Verify signature, Rate limit, Fault injection) answers and stops the branch.
- If a step throws, DevEcho answers `500` with `{ "errorMessage": "...", "flow": "...", "processor": "..." }` and an `X-DevEcho-Error` header. Write your own error bodies with an `errorMessage` field too, so callers see one shape.

Use branches for **scenarios**. A good mock of an upstream has a happy path in the Catch-all and one branch per failure the consuming service has to handle (missing auth, not found, declined, validation error, timeout, rate limited). Trigger scenarios with data the caller already sends (a magic card number, an id prefix) or with a test-only header such as `X-Mock-Scenario`.

## Flow JSON (the seed and export format)

A seed file is a **JSON array of flow objects**, the same shape Export writes and `POST /admin/api/flows` takes, with no ids or dates. Property names are camelCase.

```json
[
  {
    "name": "Orders: get order",
    "description": "Optional free text.",
    "method": "GET",
    "pathTemplate": "/api/orders/{id}",
    "priority": 0,
    "enabled": true,
    "branches": [
      {
        "name": "Unknown order",
        "enabled": true,
        "isCatchAll": false,
        "conditions": [
          { "source": "route", "key": "id", "operator": "startsWith", "value": "missing" }
        ],
        "processors": [
          { "type": "response-setup", "enabled": true, "settings": { "statusCode": 404 } },
          {
            "type": "scriban-body",
            "enabled": true,
            "settings": {
              "contentType": "application/json",
              "template": "{ \"errorMessage\": \"No order {{ request.route.id }}.\" }"
            }
          }
        ]
      },
      {
        "name": "Catch-all",
        "enabled": true,
        "isCatchAll": true,
        "conditions": [],
        "processors": [
          {
            "type": "response-setup",
            "enabled": true,
            "settings": {
              "statusCode": 200,
              "headers": [ { "name": "Cache-Control", "value": "no-store" } ]
            }
          },
          {
            "type": "scriban-body",
            "enabled": true,
            "name": "Order body",
            "settings": {
              "contentType": "application/json",
              "template": "{\n  \"id\": \"{{ request.route.id }}\",\n  \"status\": \"shipped\",\n  \"customer\": \"{{ fake.person.full_name }}\"\n}"
            }
          }
        ]
      }
    ]
  }
]
```

### Flow

| Property | Type | Notes |
| --- | --- | --- |
| `name` | string | Required, up to 200 characters. Say what the call does (`"Create payment"`); use `group` for the upstream's name. |
| `description` | string | Optional. |
| `method` | string | See the list above. |
| `pathTemplate` | string | Required. Must not start with the admin path. `/` is reserved too while `DevEcho__RedirectRootToAdmin` is on (the default). |
| `priority` | int | Higher wins when two flows match. Use `0` unless you need ordering. |
| `enabled` | bool | |
| `group` | string | Optional, up to 100 characters. The heading the flow is listed under, such as the upstream's name (`"Payments"`). Made if it doesn't exist; names ignore case. `""` is no group; left out of a `PUT` or a replacing import, the flow stays where it is. |
| `groupEnabled` | bool | Optional. `false` makes a new group switched off, so none of its flows answer. An existing group keeps its state, except when an import or seed replaces flows. |
| `branches` | array | Ordered. The Catch-all goes last. |

Seeding and import identify a flow by **method + path**, not by name.

### Branch

| Property | Type | Notes |
| --- | --- | --- |
| `name` | string | Required except on the Catch-all, which is always called `Catch-all`. |
| `enabled` | bool | A disabled branch is skipped. |
| `isCatchAll` | bool | Exactly one per flow; DevEcho adds it if missing. |
| `conditions` | array | All must pass. Must be empty on the Catch-all. |
| `processors` | array | Steps, Response setup first. |

### Condition

| Property | Notes |
| --- | --- |
| `source` | `header`, `query`, `route`, `form`, `json`, `body` (raw text, no key), `template` |
| `key` | Required for `header`, `query`, `route`, `form`, `json`. Header names are case-insensitive. A `json` key is a dot path such as `order.items[0].id`. |
| `operator` | `equals`, `notEquals`, `contains`, `startsWith`, `regex`, `exists`, `notExists` |
| `value` | The value to compare. Not needed for `exists`/`notExists`. |
| `ignoreCase` | Optional bool. |

A `template` condition has no key or operator: its `value` is a Scriban template that must render `true`, for example `{{ store.payments[request.route.id] != null }}` or `{{ request.json.amount > 10000 }}`.

### Processor step

| Property | Notes |
| --- | --- |
| `type` | The processor's type id, e.g. `response-setup`, `scriban-body` (see [Processor reference](#processor-reference)). |
| `enabled` | The first step is always treated as enabled. |
| `name` | Optional label, up to 80 characters. Shown in the UI and in History step traces. |
| `settings` | Object. Settings you leave out take their defaults from `GET /admin/api/processors`. Set the ones that matter so the file reads clearly. |

Numbers can be JSON numbers or strings (`200` or `"200"`). Rows (headers, actions, variables) are arrays of objects, e.g. `"headers": [ { "name": "X-Id", "value": "{{ guid }}" } ]`.

### Secrets

Never put real secrets in a seed file. Any password or secret setting (Send email password, Publish message connection strings, Auth check / Issue token / Verify signature secrets) can be written as `{{ env.NAME }}`, and DevEcho reads that environment variable when the step runs. Set the variable on the DevEcho container, for example from an Aspire secret parameter. Export writes secrets this way as `{{ env.DEVECHO_<FLOW>_<FIELD> }}`.

For what a step sends to another system, mark the header (`webhook`, `callback-later`, `proxy`, `record-replay` `headers`; `publish-message` `properties`): `{ "name": "X-Api-Key", "value": "{{ env.CARRIER_KEY }}", "secret": true }`. A secret header is the whole value, not a template. For part of a URL, header or body, `webhook`, `callback-later` and `publish-message` take `"secrets": [ { "name": "token", "value": "{{ env.CARRIER_TOKEN }}" } ]`, used as `{{ secrets.token }}`. Both show as dots everywhere. A saved one comes back as `enc:...`; send it back unchanged to keep it. It only works for the host it was saved for, so send the value again when the URL's host changes.

## Rules every flow must follow

The server enforces these on validate, save, import and seed. A seed flow that breaks one is skipped (logged, and `/admin/health/startup` goes `Degraded`).

1. **Response setup first, once.** Every branch's first step is `response-setup`, and no other step in the branch may be one.
2. **One body writer per branch.** Body writers: `scriban-body`, `static-body`, `file-download`, `static-file`, `proxy`, `record-replay`, `sequence`, `redirect`, `slow-stream`, `server-sent-events`, `async-job`, `multipart-response`. `graphql`, `grpc`, `websocket` and `oauth-server` also count as the body writer. `soap-xml` does not (it goes alongside one).
3. **One Catch-all**, last, with no conditions. Every other branch has a name.
4. **`saveAs` names** (the `vars.<name>` a step saves its result as) are letters, digits and `_`, start with a letter, are unique within the branch, and don't clash with names some steps always write: `validation`, `auth`, `signature`, `rate_limit`, `graphql`, `grpc`, `idempotency`, `cold_start`, `load`.
5. **No reading `vars.x` before it exists.** A step can only read `vars.x` if an earlier step saves `x`. This includes Response setup headers: they render when Response setup runs, which is first, so they can only use `request`, `date`, `guid` and the like, never `vars` from later steps.
6. **Templates compile.** Every setting containing `{{ }}` is compiled; syntax errors are reported against the field. Content-Type settings are used as written (no templates).
7. **Required settings are present**, numbers are whole and in range, choices are from the listed options, header names are valid and unique per step.
8. **Store transactions balance.** `commit`/`rollback` need an earlier `begin`; no second `begin` while one is open; a `begin` needs steps after it.
9. **Paths:** nothing under the admin path, valid route template, `/` only when root redirect is off.

Status codes: Response setup takes 100 to 599 as a plain number (not a template). For request-dependent status codes, add a branch. `204` and `304` never carry a body.

## Templates (Scriban)

Most text settings are [Scriban](https://github.com/scriban/scriban) templates. Inside `{{ }}` you can read:

| Name | Holds |
| --- | --- |
| `request` | `method`, `path`, `query`, `route`, `headers`, `body` (raw text), `json` (parsed body), `form`, `id` (the request id), `remote_ip` |
| `response` | The response so far: `status_code`, `headers`, `body`, `json` |
| `previous` | The step before: `body`, `json`, `status_code` |
| `steps` | Every earlier step's output, by position |
| `vars` | Values saved by earlier steps (`saveAs`, Set variables, Fake data, checks) |
| `store` | Stateful stores: `store.<name>[key].<field>` |
| `flow`, `branch` | `name` and `id` |

Helpers: `guid`, `date.now` (format with `date.to_string '%FT%TZ'`), `to_json value`, `parse_json text`, `value | remove_whitespace` (every space, tab and line break), `value | trim` (both ends), `hmac.sha256 text key`, `fake.name`, `fake.email`, `fake.uuid`, `fake.between 1 10`, `fake.pick [...]`, and every Bogus generator as `fake.<group>.<kind>` in snake case, with the groups the Fake data step lists (`fake.person.full_name`, `fake.vehicle.vin`, `fake.phone.phone_number`), plus all Scriban built-ins (`string.upcase`, `array.size`, ...).

Tips that avoid broken JSON:

- **Header keys are lower case** in templates: `request.headers["x-api-key"]`, never `request.headers["X-Api-Key"]`. Use brackets for names with dashes.
- **Strings from the request go through `to_json`**, which adds the quotes and escapes: `"reference": {{ to_json request.json.reference }}`. Hand-quoting (`"{{ request.json.reference }}"`) breaks on quotes and gives `""` instead of `null` for missing values.
- Numbers can go in bare: `"amount": {{ request.json.amount }}`.
- In a seed file the template is a JSON string, so escape quotes (`\"`) and write newlines as `\n`.
- `static-body` is never templated. Use it for fixed bodies, especially ones that contain `{{`.

## Processor reference

Ask the running server for the full, current schema; it lists every setting with its kind, default, options and whether it is required:

```powershell
(Invoke-RestMethod http://localhost:5080/admin/api/processors) |
    ForEach-Object { "{0} ({1}){2}" -f $_.type, $_.category, $(if ($_.isBodyWriter) { ' [body writer]' } else { '' }) }
```

The ones you will use most when mocking an upstream:

| Type | Does | Key settings |
| --- | --- | --- |
| `response-setup` | Status and headers. Always first. | `statusCode` (100–599), `headers` rows `{ name, value }` (values are templates; empty removes the header) |
| `scriban-body` | Templated body. | `template`, `contentType` (default `application/json`) |
| `static-body` | Body exactly as written. | `body`, `contentType` (one of the listed types) |
| `sequence` | Next response from a list on each call (polling, retries). | `mode` `cycle`/`stopAtLast`/`random`, `key` (template, one sequence per value), `responses` rows `{ status, contentType, body }` |
| `validate-request` | JSON Schema, OpenAPI or required headers. Stops with an error on failure. | `mode` `jsonSchema`/`openApi`/`headers`, `schema`, `openApi`, `requiredHeaders`, `onFailure` `stop`/`continue`, `failureStatus`, `failureBody` (reads `validation.errors`) |
| `check-response` | Compares the final answer with an OpenAPI spec (status, headers, content type, JSON body). Must be the last step; only `note`-like steps may follow. Runs even after a step that already answered. | `openApi` (required, 3.x or Swagger 2.0), `pathPrefix` (start of the request path that the spec doesn't have; empty uses its `servers`), `onMismatch` `report` (History tag `spec mismatch`, `X-DevEcho-Spec-Mismatch` header)/`fail` (500) |
| `auth-check` | Bearer JWT, Basic or API key. | `mode` `jwt`/`basic`/`apiKey`, `secret`, `headerName`, `apiKeys` (comma separated), `users` rows, `onFailure` `401`/`continue` |
| `set-variables` | Computes values once into `vars`. | `variables` rows `{ name, value }`; `value` is an expression **without** braces, e.g. `"\"pay_\" + (guid \| string.slice 0 8)"` |
| `fake-data` | Bogus data into `vars.<saveAs>`. | `values` rows `{ name, kind }` (`person.fullName`, `vehicle.vin`, ...), `shape` `one`/`list`, `count`, `seed` (same seed, same data), `saveAs` |
| `store` | Remembers values between requests. | `storeName`, `key` (required, template), `scope` `all`/`flow`, `forgetAfter` (`01:00:00`, `1.00:00:00`, ... or empty for never; counts from when the record goes quiet, so each change by this step starts it again), `actions` rows `{ action: set/increment/push/remove, field, value }` |
| `store-transaction` | Atomic read-then-change of stores. | `action` `begin`/`commit`/`rollback`, `atEnd` `commit`/`rollback`/`commitUnlessFailed` |
| `paginate` | Pages a list from `vars` or `store`. | `source` (expression), `style` `page`/`offset`/`cursor`, `saveAs` (default `page`) |
| `issue-token` | Signs a JWT for login mocks. | `secret`, `subject`, `claims`, `expiresInSeconds`, `saveAs` (default `token`) |
| `call-flow` | Runs another flow's first matching branch here, so auth checks and error bodies live in one place. Its answer ends the request when it writes a body, stops or sets a status of 400 or above; otherwise the steps after this one run. | `flow` (method and path, such as `"POST /shared/check-key"`; a flow in the same file or already on the server), `flowName` (optional, tells two flows on one route apart), `values` rows `{ name, value }` set in `vars` first (`value` is an expression without braces), `keepStatus` (switch: ignore the called flow's status) |
| `delay` | Waits. | `milliseconds`, `randomMarginPercent` |
| `latency-profile` | Realistic latency percentiles. | `minMs`, `p50Ms`, `p95Ms`, `p99Ms`, `maxMs` |
| `fault-injection` | Random or every-Nth failures, hangs, dropped connections. | `when` `random`/`nth`/`always`, `chance`, `everyN`, `fault` `error`/`hang`/`drop`/`truncate`, `status`, `body` |
| `rate-limit` | 429 after N calls per window. | `key`, `limit`, `windowSeconds` |
| `webhook` | Calls out (now). | `method`, `url`, `headers`, `body`, `secrets`, `saveAs`, `waitForResponse` |
| `post-to-inbox` | Posts a message to the Messages tab of the DevEcho Inbox: fake SMS, push, any event. Nothing is sent on. | `channel` (required, such as `SMS`), `title`, `from`, `to`, `body`, `details` (name/value rows), `saveAs` (default `posted`, has `id`) |
| `publish-message` | Publishes to a queue or topic, or posts it to the DevEcho Inbox. | `deliverTo` `inbox` (no broker or connection settings needed)/`broker` (the default when left out); `broker` `rabbitmq`/`kafka`/`serviceBus`/`sqs`; RabbitMQ `amqpUri`, `exchange`, `routingKey`; Kafka `bootstrapServers`, `topic`, `key`; Service Bus `connectionString`, `entity`, `subject`; SQS `queueUrl`, `region`, `serviceUrl`, `accessKeyId`, `secretAccessKey`, `messageGroupId`; all: `body`, `properties`, `secrets`, `saveAs` (default `message`) |
| `callback-later` | Calls out after a delay (async callbacks). | `url`, `headers`, `body`, `secrets`, `delayMs`, `retries` |
| `send-email` | Sends mail to the DevEcho Inbox or a real SMTP server. | `deliverTo` `inbox`/`smtp`, `from`, `to`, `cc`, `subject`, `bodyFormat` `text`/`html`, `body` |
| `proxy` | Forwards to the real upstream. | `baseUrl`, `headers` (added to the caller's), `recordReplies` (turns real replies into draft branches) |
| `record-replay` | Calls the real API once, replays after. | `baseUrl`, `headers` (added to the caller's), `mode`, `matchOn`, `storeName` |
| `expectations` | Counts calls for test assertions. | `name`, `value` (template recorded per call) |
| `note` | Does nothing; a comment for people reading the branch. Use it to explain why a branch or step exists. | `text` (plain text, up to 4000 characters, never a template) |
| `todo` | Does nothing; a reminder of unfinished work. The flow gets a "to do" badge on the Flows page. | `text` (plain text, up to 4000 characters) |
| `link` | Does nothing; a link to a spec, ticket or the real API's docs, opened from the editor. | `url` (http or https, not a template), `label` (optional) |
| `section` | Does nothing; a heading for the steps after it, up to the next section. The editor can fold them. | `title` (up to 60 characters) |
| `breakpoint` | Does nothing for real requests or in Test. In Debug, Run to next pause stops right after it. | `when` (optional expression; pause only when true) |
| `tag-request` | Adds labels to the request's History entry; `GET {admin}/api/history?tag=x` filters by one (any case). | `tags` (comma-separated, templates allowed; up to 10 per request, 40 characters each) |
| `snapshot` | Saves `vars`, the response so far and (optionally) the store with this step in History. Changes nothing. | `includeStore` (switch, default on) |

Other types: `async-job`, `capture-upload`, `cold-start`, `compress`, `conditional-response`, `cors`, `file-download`, `freeze-clock`, `graphql`, `grpc`, `idempotency-key`, `load-latency`, `log`, `multipart-response`, `oauth-server`, `redirect`, `server-sent-events`, `set-cookie`, `slow-stream`, `soap-xml`, `static-file`, `time-window`, `transform-json`, `verify-signature`, `webhook-signature`, `websocket`, `weighted-random`. The human guides in [`docs/guides`](guides) explain each one.

### Share steps between flows

When three or more flows start with the same check or end in the same error body, put it in its own flow and call it with `call-flow`:

- Give the shared flow an unused path such as `POST /shared/check-key` and `"enabled": false`. It can still be called, and doesn't answer requests itself.
- Put `call-flow` before the branch's own body step. If the called flow can write a body, calling it after one is an error.
- `flow`, `branch` and `steps` in the called flow's templates are its own; `vars`, `request` and `response` are shared.
- No loops, at most 5 flows deep. Validating a single flow with `POST /admin/api/flows/validate` needs the called flow to be on the server already, so import the shared ones first.

## Validate before you hand it over

Do not hand over a seed file you haven't validated. Start DevEcho (no flows needed):

```powershell
docker run --rm -d --name devecho -p 5080:8080 -p 2525:2525 ghcr.io/odickins/devecho:latest
```

Then check every flow in the file. [`validate-flows.ps1`](examples/aspire-payments-mock/validate-flows.ps1) posts each flow to the validate endpoint and prints the problems by field:

```powershell
./docs/examples/aspire-payments-mock/validate-flows.ps1 -File ./mocks/flows.json -BaseUrl http://localhost:5080
```

```text
OK    POST /v1/payments  (Payments: create payment)
FAIL  GET /admin/x  (Payments: get payment): 1 field needs fixing.
      pathTemplate: Paths starting with /admin are reserved for the admin UI and API.
```

The answer for one flow looks like this; each key is the path of the field to fix:

```json
{
  "valid": false,
  "errorMessage": "1 field needs fixing.",
  "errors": {
    "branches[3].processors[0].headers[0].value": [
      "vars.payment_id is saved by Step 3 (Make payment id), which runs after this one. Move this step below it."
    ]
  }
}
```

Fix and re-run until every flow is `OK`. Then **run the scenarios** without saving the flows, with the test endpoint (body: `{ "flow": <one flow>, "request": { "method", "path", "query": [{name,value}], "headers": [{name,value}], "body": "<text>" } }`):

```powershell
$flow = (Get-Content ./mocks/flows.json -Raw | ConvertFrom-Json)[1]
$test = @{
    flow    = $flow
    request = @{ method = "GET"; path = "/v1/payments/pay_unknown"; headers = @(@{ name = "Authorization"; value = "Bearer x" }) }
} | ConvertTo-Json -Depth 64
Invoke-RestMethod -Method Post http://localhost:5080/admin/api/flows/test -ContentType application/json -Body $test |
    Select-Object branchName, statusCode, body, error
```

Or load the whole file into the running server and call it for real (`onConflict=replace` overwrites flows with the same method and path; the default, `skip`, leaves them alone):

```powershell
Invoke-RestMethod -Method Post "http://localhost:5080/admin/api/flows/import?onConflict=replace" -ContentType application/json -InFile ./mocks/flows.json
Invoke-RestMethod http://localhost:5080/v1/payments/pay_unknown -SkipHttpErrorCheck
```

After a seeded start, `GET /admin/health/startup` shows the seed result (`added`, `replaced`, `rejected`) under `checks.seed`.

## Wire it into .NET Aspire

Two settings make DevEcho load your flows at every start:

| Setting | Use |
| --- | --- |
| `DevEcho__SeedFile` | Path of the JSON file inside the container. |
| `DevEcho__SeedMode` | `replace` for Aspire: the file is the source of truth on every run. (`add`, the default, keeps flows edited in the UI.) |

Keep the file next to the AppHost (e.g. `mocks/flows.json`), bind-mount it read-only, and give the DevEcho resource **the name of the upstream it replaces**. Then the consuming service's service discovery name, and the config key it reads, stay the same as in production.

The AppHost below targets Aspire 17 (`Microsoft.NET.Sdk` with `Aspire.Hosting.AppHost` and `Aspire.Hosting.Dotnet`; see [`AppHost.csproj`](examples/aspire-payments-mock/AppHost.csproj)). It builds with no warnings.

```csharp
var builder = DistributedApplication.CreateBuilder(args);

// DevEcho stands in for the real payments provider. Name the resource after the upstream it replaces, so service
// discovery hands Shop.Api "http://payments" just as it would in an environment with the real thing.
var payments = builder
    .AddContainer("payments", "ghcr.io/odickins/devecho", "latest")
    .WithHttpEndpoint(targetPort: 8080, name: "http")               // mocks on every path, admin UI at /admin
    .WithEndpoint(targetPort: 2525, name: "smtp", scheme: "tcp")    // SMTP inbox: mail sent here shows on the Inbox page
    .WithBindMount("./mocks/flows.json", "/seed/flows.json", isReadOnly: true)
    .WithEnvironment("DevEcho__SeedFile", "/seed/flows.json")
    .WithEnvironment("DevEcho__SeedMode", "replace")                // the file wins on every start
    .WithHttpHealthCheck("/admin/health/ready");

var smtp = payments.GetEndpoint("smtp");

builder.AddDotnetProject("shop-api", "../Shop.Api/Shop.Api.csproj")
    // Service discovery: sets services__payments__http__0, so "http://payments" resolves to DevEcho.
    .WithReference(payments.GetEndpoint("http"))
    // Or plain configuration, for apps that read a base URL setting instead.
    .WithEnvironment("Payments__BaseUrl", payments.GetEndpoint("http"))
    .WithEnvironment("Smtp__Host", smtp.Property(EndpointProperty.Host))
    .WithEnvironment("Smtp__Port", smtp.Property(EndpointProperty.Port))
    .WaitFor(payments);

builder.Build().Run();
```

On older Aspire versions (9.x, `Aspire.AppHost.Sdk`), use `builder.AddProject<Projects.Shop_Api>("shop-api")` instead of `AddDotnetProject`; the rest is the same.

How the consuming service reaches the mock, pick one:

- **Service discovery.** With `AddServiceDiscovery()` and `ConfigureHttpClientDefaults(h => h.AddServiceDiscovery())` (or the usual ServiceDefaults project), an `HttpClient` with `BaseAddress = new Uri("http://payments")` resolves to DevEcho.
- **Configuration.** The service already reads a base URL setting (`Payments:BaseUrl`); the AppHost sets it to the DevEcho endpoint. Nothing in the service changes.
- **Mail.** Point the service's SMTP host and port at the `smtp` endpoint. No credentials or TLS needed (STARTTLS is offered if the client wants it).

One DevEcho can mock several upstreams at once (different paths), or you can add one container per upstream, each with its own seed file, so each keeps its own service name.

Secrets referenced as `{{ env.NAME }}` in the file come from Aspire parameters:

```csharp
var loginSecret = builder.AddParameter("devecho-login-secret", secret: true);
payments.WithEnvironment("DEVECHO_LOGIN_SECRET", loginSecret);
```

If a flow calls back into another service (webhooks, `callback-later`), remember DevEcho runs in a container: use `host.docker.internal` (or the target's container endpoint) in the URL, not `localhost`.

Without Aspire, the same settings work in Docker Compose:

```yaml
services:
  payments:
    image: ghcr.io/odickins/devecho:latest
    ports: ["127.0.0.1:5080:8080", "127.0.0.1:2525:2525"]
    environment:
      DevEcho__SeedFile: /seed/flows.json
      DevEcho__SeedMode: replace
    volumes:
      - ./mocks/flows.json:/seed/flows.json:ro
```

## Mock sign-in (identity providers)

For sign-in and API tokens, don't build an OAuth flow by hand: DevEcho has mock identity providers (Identity page) for Microsoft Entra ID, Auth0, Okta, Keycloak, Google, Amazon Cognito, plain OpenID Connect and plain SAML 2.0. Each answers at `/admin/idp/<slug>` with the real provider's paths, issuer and claim shapes, and its own signing keys. Nobody types a password: the sign-in page lists the configured people and the developer picks one. `docs/guides/03-identity.md` has the details.

From an AppHost:

```csharp
var devEcho = builder.AddDevEcho()
    .WithEntraId(entra => entra
        .WithUser("alex@contoso.onmicrosoft.com", "Alex Admin", u => u.WithGroupMembership("App Admins").WithRoles("Admin"))
        .WithApp("web", app => app.WithRedirectUri(web))
        .WithApp("api", app => app.WithScopes("access_as_user")));

web.WithDevEchoEntraId(devEcho, app: "web");      // AzureAd__* for Microsoft.Identity.Web
api.WithDevEchoEntraId(devEcho, app: "api");
other.WithDevEchoIdentity(devEcho, "keycloak", "web"); // Authentication__Authority, ClientId, ...
```

Things that trip agents up:

- DevEcho is plain HTTP. Microsoft.Identity.Web needs `AzureAd:RequireHttpsMetadata=false` and `AzureAd:TokenValidationParameters:ValidIssuers` (both set by `WithDevEchoEntraId`); a web app (`AddMicrosoftIdentityWebApp`) also needs `Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o => o.RequireHttpsMetadata = false)` in code. Don't set `AzureAd:Audience` for v2 APIs.
- Without `WithStrictApps()`, any client id and redirect URI is accepted, so apps work before they're registered.
- Tests can get tokens without a browser: the token endpoint takes `grant_type=password` (password ignored) and `client_credentials`.
- To protect a mocked API with one of these providers, add an `identity-check` step: `{ "type": "identity-check", "settings": { "provider": "entra", "groups": "App Admins", "roles": "Admin", "match": "any", "onFailure": "stop" } }` (401 for a bad token, 403 for missing groups/roles/scopes/claims; result in `vars.identity`).
- Outside Aspire, providers load from a JSON array at `DevEcho__IdentitySeedFile` (export format from the Identity page, or `POST /admin/api/identity/providers/export`; client secrets are in it as plain text).

## Assert what happened from tests

DevEcho records everything, so integration tests can check the calls the service made:

- **Call counts:** add an `expectations` step (`name`, optional `value` template) to the branch, then `DELETE /admin/api/expectations/{name}` before the test and `GET /admin/api/expectations/{name}/verify?times=1&value=order-42` after it. `200` means it matched, `417` means it didn't; both bodies carry `{ ok, count, expected, message, calls }`. Also `?atLeast=1`, `?atMost=2`.
- **Mail:** `GET /admin/api/mail?search=buyer@example.test&field=recipient` (`field` is `all`, `recipient`, `sender`, `subject` or `body`) lists what arrived; `GET /admin/api/mail/{id}` has the full message.
- **History:** `GET /admin/api/history` lists requests with the flow and branch that answered.

- **Reset:** `DELETE` on `/admin/api/expectations`, `/admin/api/stores`, `/admin/api/mail`, `/admin/api/messages`, `/admin/api/uploads` and `/admin/api/history` empties each one. `POST /admin/api/steps/reset` starts sequences, rate limits, idempotency keys, async jobs, "every Nth" faults and cold starts again.

In .NET tests, use the `DevEcho.Testing` package ([readme](../DevEcho.Testing/README.md)) instead of calling these by hand:

```csharp
using var devEcho = new DevEchoClient("http://localhost:5080");
await devEcho.ResetAsync();
// ... run the service under test ...
await devEcho.VerifyCalledAsync("payment-created", times: 1, value: "order-42");
var receipt = await devEcho.WaitForEmailAsync(recipient: "buyer@example.test", subject: "Receipt");
```

With plain HTTP:

```csharp
// After the service under test has run:
var verify = await devEcho.GetAsync("/admin/api/expectations/payment-created/verify?times=1&value=order-42");
Assert.Equal(HttpStatusCode.OK, verify.StatusCode);

var mail = await devEcho.GetFromJsonAsync<JsonObject>("/admin/api/mail?search=buyer@example.test&field=recipient");
Assert.Equal(1, (int)mail!["total"]!);
```

## Worked example: payments provider and email API

The full example is in [`docs/examples/aspire-payments-mock`](examples/aspire-payments-mock):

| File | What it is |
| --- | --- |
| [`flows.json`](examples/aspire-payments-mock/flows.json) | Seed file with three flows (below). |
| [`AppHost.cs`](examples/aspire-payments-mock/AppHost.cs), [`AppHost.csproj`](examples/aspire-payments-mock/AppHost.csproj) | The AppHost above. |
| [`Shop.Api.Program.cs`](examples/aspire-payments-mock/Shop.Api.Program.cs) | A minimal API that pays through the provider and emails a receipt over SMTP. |
| [`validate-flows.ps1`](examples/aspire-payments-mock/validate-flows.ps1) | Validates a seed file against a running DevEcho. |

The scenario: `Shop.Api` calls a payments provider (`POST /v1/payments`, `GET /v1/payments/{id}`) and sends receipts by SMTP. Some services use an HTTP email API instead, so the file also mocks one (`POST /v3/mail/send`) that drops each message into the DevEcho Inbox.

**`POST /v1/payments`**, branches in order:

| Branch | When | Answer |
| --- | --- | --- |
| No API key | `Authorization` header missing | `401 { errorMessage }` |
| Card declined | `card.number` is `4000000000000002` | `402 { errorMessage, code: "card_declined", reference }` |
| Upstream timeout | `X-Mock-Scenario: timeout` | waits 3 s, then `504 { errorMessage }` |
| Catch-all | anything else | validates the body (`422` with details if wrong), makes a `pay_...` id, answers `201` with the payment, stores it in store `payments` under the id, counts the call as `payment-created` |

**`GET /v1/payments/{id}`**: a template condition finds the payment in the store and answers `200` with it; the Catch-all answers `404 { errorMessage }`.

**`POST /v3/mail/send`**: Send email to the Inbox with `from`, `to`, `subject` and `html` from the request, then `202 { messageId, status: "queued" }`.

```json
[
  {
    "name": "Payments: create payment",
    "description": "Mock of POST /v1/payments on the payments provider.",
    "method": "POST",
    "pathTemplate": "/v1/payments",
    "priority": 0,
    "enabled": true,
    "branches": [
      {
        "name": "No API key",
        "enabled": true,
        "isCatchAll": false,
        "conditions": [
          { "source": "header", "key": "Authorization", "operator": "notExists" }
        ],
        "processors": [
          { "type": "response-setup", "enabled": true, "settings": { "statusCode": 401 } },
          {
            "type": "static-body",
            "enabled": true,
            "settings": {
              "contentType": "application/json",
              "body": "{ \"errorMessage\": \"Missing Authorization header.\" }"
            }
          }
        ]
      },
      {
        "name": "Card declined",
        "enabled": true,
        "isCatchAll": false,
        "conditions": [
          { "source": "json", "key": "card.number", "operator": "equals", "value": "4000000000000002" }
        ],
        "processors": [
          { "type": "response-setup", "enabled": true, "settings": { "statusCode": 402 } },
          {
            "type": "scriban-body",
            "enabled": true,
            "settings": {
              "contentType": "application/json",
              "template": "{\n  \"errorMessage\": \"The card was declined.\",\n  \"code\": \"card_declined\",\n  \"reference\": {{ to_json request.json.reference }}\n}"
            }
          }
        ]
      },
      {
        "name": "Upstream timeout",
        "enabled": true,
        "isCatchAll": false,
        "conditions": [
          { "source": "header", "key": "X-Mock-Scenario", "operator": "equals", "value": "timeout", "ignoreCase": true }
        ],
        "processors": [
          { "type": "response-setup", "enabled": true, "settings": { "statusCode": 504 } },
          { "type": "delay", "enabled": true, "settings": { "milliseconds": 3000, "randomMarginPercent": 0 } },
          {
            "type": "static-body",
            "enabled": true,
            "settings": {
              "contentType": "application/json",
              "body": "{ \"errorMessage\": \"The payments provider timed out.\" }"
            }
          }
        ]
      },
      {
        "name": "Catch-all",
        "enabled": true,
        "isCatchAll": true,
        "conditions": [],
        "processors": [
          {
            "type": "response-setup",
            "enabled": true,
            "settings": {
              "statusCode": 201,
              "headers": [
                { "name": "X-Request-Id", "value": "{{ request.id }}" }
              ]
            }
          },
          {
            "type": "validate-request",
            "enabled": true,
            "name": "Check body",
            "settings": {
              "mode": "jsonSchema",
              "schema": "{\n  \"type\": \"object\",\n  \"required\": [\"amount\", \"currency\", \"card\"],\n  \"properties\": {\n    \"amount\": { \"type\": \"integer\", \"minimum\": 1 },\n    \"currency\": { \"type\": \"string\", \"minLength\": 3, \"maxLength\": 3 },\n    \"reference\": { \"type\": \"string\" },\n    \"card\": {\n      \"type\": \"object\",\n      \"required\": [\"number\"],\n      \"properties\": { \"number\": { \"type\": \"string\" } }\n    }\n  }\n}",
              "onFailure": "stop",
              "failureStatus": 422,
              "failureBody": "{\n  \"errorMessage\": \"The payment request is not valid.\",\n  \"details\": {{ validation.errors | to_json }}\n}"
            }
          },
          {
            "type": "set-variables",
            "enabled": true,
            "name": "Make payment id",
            "settings": {
              "variables": [
                { "name": "payment_id", "value": "\"pay_\" + (guid | string.replace \"-\" \"\" | string.slice 0 16)" }
              ]
            }
          },
          {
            "type": "scriban-body",
            "enabled": true,
            "settings": {
              "contentType": "application/json",
              "template": "{\n  \"id\": \"{{ vars.payment_id }}\",\n  \"status\": \"succeeded\",\n  \"amount\": {{ request.json.amount }},\n  \"currency\": {{ to_json request.json.currency }},\n  \"reference\": {{ to_json request.json.reference }},\n  \"createdAt\": \"{{ date.now | date.to_string '%FT%TZ' }}\"\n}"
            }
          },
          {
            "type": "store",
            "enabled": true,
            "name": "Remember payment",
            "settings": {
              "storeName": "payments",
              "scope": "all",
              "key": "{{ vars.payment_id }}",
              "forgetAfter": "1.00:00:00",
              "actions": [
                { "action": "set", "field": "payment", "value": "{{ response.body }}" }
              ]
            }
          },
          {
            "type": "expectations",
            "enabled": true,
            "settings": { "name": "payment-created", "value": "{{ request.json.reference }}" }
          }
        ]
      }
    ]
  },
  {
    "name": "Payments: get payment",
    "description": "Mock of GET /v1/payments/{id}: answers with what create stored.",
    "method": "GET",
    "pathTemplate": "/v1/payments/{id}",
    "priority": 0,
    "enabled": true,
    "branches": [
      {
        "name": "Known payment",
        "enabled": true,
        "isCatchAll": false,
        "conditions": [
          { "source": "template", "value": "{{ store.payments[request.route.id] != null }}" }
        ],
        "processors": [
          { "type": "response-setup", "enabled": true, "settings": { "statusCode": 200 } },
          {
            "type": "scriban-body",
            "enabled": true,
            "settings": {
              "contentType": "application/json",
              "template": "{{ to_json store.payments[request.route.id].payment }}"
            }
          }
        ]
      },
      {
        "name": "Catch-all",
        "enabled": true,
        "isCatchAll": true,
        "conditions": [],
        "processors": [
          { "type": "response-setup", "enabled": true, "settings": { "statusCode": 404 } },
          {
            "type": "scriban-body",
            "enabled": true,
            "settings": {
              "contentType": "application/json",
              "template": "{ \"errorMessage\": \"No payment with id {{ request.route.id }}.\" }"
            }
          }
        ]
      }
    ]
  },
  {
    "name": "Email API: send",
    "description": "Mock of an email provider's send endpoint. Messages land in the DevEcho Inbox instead of being delivered.",
    "method": "POST",
    "pathTemplate": "/v3/mail/send",
    "priority": 0,
    "enabled": true,
    "branches": [
      {
        "name": "Catch-all",
        "enabled": true,
        "isCatchAll": true,
        "conditions": [],
        "processors": [
          { "type": "response-setup", "enabled": true, "settings": { "statusCode": 202 } },
          {
            "type": "send-email",
            "enabled": true,
            "settings": {
              "deliverTo": "inbox",
              "from": "{{ request.json.from }}",
              "to": "{{ request.json.to }}",
              "subject": "{{ request.json.subject }}",
              "bodyFormat": "html",
              "body": "{{ request.json.html }}",
              "saveAs": "email",
              "onFailure": "stop",
              "waitUntilSent": true
            }
          },
          {
            "type": "scriban-body",
            "enabled": true,
            "settings": {
              "contentType": "application/json",
              "template": "{ \"messageId\": \"{{ guid }}\", \"status\": \"queued\" }"
            }
          }
        ]
      }
    ]
  }
]
```

Things this example shows on purpose:

- The `X-Request-Id` header uses `request.id`, not `vars.payment_id`: Response setup runs first, before Set variables saves the id. The validator rejects the `vars` version with *"vars.payment_id is saved by Step 3 (Make payment id), which runs after this one"*.
- The `store` step comes **after** the body writer so it can save `response.body`. A value that renders as JSON is stored as JSON, so the GET flow can write it back with `to_json`.
- `scope: "all"` shares the store between the two flows. `scope: "flow"` would hide it from the GET flow.
- Failure branches come before the Catch-all and are triggered by data the caller controls.

The service side ([`Shop.Api.Program.cs`](examples/aspire-payments-mock/Shop.Api.Program.cs)) is ordinary code: an `HttpClient` whose base address is `Payments:BaseUrl` or `http://payments`, and an `SmtpClient` on `Smtp:Host` / `Smtp:Port`. Run against this seed file, `POST /orders/order-77/pay` answered `200` with the payment and its receipt appeared in the Inbox; a declined card came back from the provider as `402` and the service turned it into `502`.

## Example prompts

Give an agent this guide (point it at `docs/AI-GUIDE.md` in the DevEcho repository, or paste it) and ask for the outcome. For example:

> Add DevEcho to our Aspire AppHost as a stand-in for the Acme Shipping API, following the DevEcho AI guide. Read our `ShippingClient` to see which endpoints we call and what we read from the replies. Write `mocks/shipping.flows.json` with a flow per endpoint: a realistic happy path in the Catch-all, and branches for 401, 404, 409 duplicate shipment, 422 validation and a timeout triggered by an `X-Mock-Scenario` header. Name the DevEcho resource `shipping` so our service discovery name stays the same, and point the API at it. Validate every flow against a running DevEcho and fix anything it reports before you finish.

> Our Notifications service sends email over SMTP and posts SMS to `https://sms.example.com/v1/messages`. Using DevEcho (see its AI guide), mock both in the AppHost: point the SMTP settings at DevEcho's SMTP endpoint, and write a seed flow for the SMS API that answers 201 with a message id, 400 when `to` isn't an E.164 number, and 429 after 5 messages per number per minute. Add an Expectations step so integration tests can check how many SMS were sent per number, and write one test that does.

> We want to demo our checkout API without touching the real payment provider. Read the provider's OpenAPI file at `docs/payments-openapi.yaml`, generate DevEcho flows for the endpoints we use (validate requests against the same OpenAPI document with a Validate request step), remember created payments in a store so GET returns them, and wire it all into the AppHost with `SeedMode=replace`. Show me the flows file, and the scenarios I can trigger.

> Replace our dependency on the real CRM in local dev with DevEcho. Start with a Proxy step that has Record replies on, so we capture real replies as draft branches; then turn the useful ones into proper branches in a seed file and drop the proxy.

What makes a prompt work well:

- **Name the upstream and where its contract lives** (a client class, an OpenAPI file, recorded traffic, docs).
- **List the scenarios** the consuming service must handle, and how a test should trigger each one.
- **Say how the service finds the upstream** (service discovery name or config key), so the agent wires the AppHost without changing service code.
- **Ask for validation** against a running DevEcho, and for the scenarios to be exercised.
- For mail, say whether the service uses **SMTP** (point it at the SMTP endpoint, no flow needed) or an **HTTP email API** (write a flow with a `send-email` step delivering to the Inbox). For SMS, push and other messages, use a `post-to-inbox` step.

## Common mistakes

| Mistake | Fix |
| --- | --- |
| Branch doesn't start with `response-setup` | Put Response setup first in every branch, the Catch-all too. |
| Two body writers in one branch (e.g. `scriban-body` + `static-body`) | Keep one. Use more branches for different bodies. |
| Status code as a template | Response setup status is a number. Add a branch per status. |
| Response setup header reads `vars.x` | It runs first. Use `request.*`, or compute the value in the body. |
| `request.headers["X-Api-Key"]` is empty | Header keys are lower case in templates: `request.headers["x-api-key"]`. |
| Body is invalid JSON when a field is missing or has a quote | Use `{{ to_json request.json.field }}` instead of `"{{ request.json.field }}"`. |
| Set variables value written as `{{ guid }}` | Set variables takes expressions without braces: `guid`, `"pay_" + guid`. |
| `store` before the body writer can't see `response.body` | Put it after the body writer. |
| GET flow can't see what POST stored | Use the same `storeName` with `scope: "all"`. |
| Flow path under `/admin`, or `/` | Pick another path, or change `DevEcho__AdminPath` / turn off `DevEcho__RedirectRootToAdmin`. |
| Seed flow silently missing | Check `GET /admin/health/startup` (`checks.seed.rejected`) or the container log, and validate the file. |
| Edits in the UI vanish on restart | That is `SeedMode=replace`. Export the flows back into the file, or use `add`. |
| Webhook from DevEcho to `localhost` fails | DevEcho is in a container; use `host.docker.internal` or the target's endpoint. |
| Real secrets in the seed file | Use `{{ env.NAME }}` and set the variable on the container. |
