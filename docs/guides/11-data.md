---
title: Variables, fake data and stores
group: Processors
---
# Variables, fake data and stores

## Set variables
Works out values once and keeps them in `vars`. Each row is a name and an expression, for example `upper` = `request.json.name | string.upcase`.

## Fake data
Generates test data with [Bogus](https://github.com/bchavez/Bogus). The **Kind** picker lists every Bogus generator, grouped like Bogus groups them: Person, Address, Phone, Internet, Company, Commerce, Finance, Vehicle, Date, Text, System, Database, Hacker, Music, Images, Reviews and Random. Pick a group, then a kind (for example **Vehicle › VIN**), or type in the search box to find one across all groups.

The list is read from Bogus itself, so when Bogus adds generators in a new version they appear here without any change to DevEcho.

Set **Same data for** to `{{ request.route.id }}` and the same id always gets the same data. Values are saved as `vars.fake.<field>`. Any template can also call a generator directly as `fake.<group>.<kind>`, for example `{{ fake.vehicle.vin }}` or `{{ fake.system.file_name }}`.

### Lists of records
Set **Make** to **A list of records** to build an array instead of one record. Each record has every field in the table.

- **How many: A fixed number** makes exactly that many.
- **How many: A random number between min and max** picks the count with Bogus. With **Same data for** set, the same seed always gives the same count and the same records.

Loop over the list with `{{ for car in vars.fake }}{{ car.vin }}{{ end }}`, or write it all out as JSON with `{{ to_json vars.fake }}`. A list holds at most 1,000 records.

## Paginate
Returns one page of a list. **List** is an expression for the whole list, e.g. `vars.customers` from Fake data, `store.orders` or `request.json.items`.

| Style | Query | Example |
| --- | --- | --- |
| Page number | `?page=2&size=10` | Pages count from 1. |
| Offset | `?offset=20&limit=10` | Like SQL. |
| Cursor | `?cursor=...&size=10` | The cursor is opaque; hand back `next_cursor`. |

The page is saved as `vars.page` (or your **Save result as** name): `items`, `page`, `size`, `offset`, `total`, `total_pages`, `has_next`, `has_previous`, `next`, `previous`, `first`, `last`, `next_cursor`, `previous_cursor`. Sizes above **Largest page size allowed** are cut down to it. With **Add a Link header** on, the response carries `rel="first"`, `"prev"`, `"next"` and `"last"` links.

Reply with a Scriban body, for example:

```
{
  "data": {{ to_json vars.page.items }},
  "page": {{ vars.page.page }},
  "total": {{ vars.page.total }},
  "next": {{ to_json vars.page.next }}
}
```

## Issue token
Signs a JWT so a flow can mock a login. Set the **Shared secret**, a **Subject** (e.g. `{{ request.json.username }}`), an optional issuer and audience, how long it lasts, and any **Extra claims** (numbers, true/false and JSON lists come out as JSON).

The token is saved as `vars.token`: `access_token`, `token_type` (`Bearer`), `expires_in`, `expires_at` and `claims`. A typical login reply:

```
{ "access_token": "{{ vars.token.access_token }}", "token_type": "Bearer", "expires_in": {{ vars.token.expires_in }} }
```

**Auth check** in Bearer JWT mode with the same secret (and issuer, if you set one) accepts these tokens, so `POST /login` then `GET /me` works end to end. Inside Auth check, the claims are in `vars.auth.claims`.

## Capture upload
Keeps uploaded files so you can look at them later. **Keep** either every file in a `multipart/form-data` request, or the whole body as one file. **Keep in** is a name to find them by; steps in other flows can share it.

- The step's **Kept files** button lists them, with a link to open each and a download button.
- `vars.uploads` lists what this request kept: `id`, `file_name`, `field`, `content_type`, `size`, `url`.
- The admin API has them too: `GET /admin/api/uploads?bucket=<name>`, `GET /admin/api/uploads/<id>/content`, and `DELETE /admin/api/uploads?bucket=<name>`.

Kept files are deleted with history, after the same retention. Files sent from Test and Debug are kept too.

## Expectations
Records each time the step runs, under a name, so an automated test can ask "was this called 3 times?", like WireMock's verify. **Also record** keeps one value per call, e.g. `{{ request.json.to }}`, so a test can ask about one recipient.

Ask from a test with a GET:

| Request | Answer |
| --- | --- |
| `/admin/api/expectations/sms-sent/verify?times=3` | `200` when it was called exactly 3 times, `417 Expectation Failed` otherwise |
| `...verify?atLeast=1` or `?atMost=2` | Ranges; with no number it means at least once |
| `...verify?times=1&value=447700900123` | Only calls that recorded this value |
| `GET /admin/api/expectations/sms-sent` | The count and the latest calls |
| `DELETE /admin/api/expectations/sms-sent` | Starts the count again; do this at the start of each test |

For .NET tests, the `DevEcho.Testing` package does this for you: `await devEcho.VerifyCalledAsync("sms-sent", times: 3)`. See [Automated tests](/guides/automated-tests).

Both answers carry `{ ok, count, expected, message, calls }`, so a failed test can print what happened. Counts are kept in memory: a restart starts them from zero. Requests sent from Test and Debug count too.

## Stateful store
Keeps values **between requests**, so a mock can remember what happened before. A store has a name, a key and fields:

- **Key** (required) picks the record: a fixed name such as `counter` for one shared record, or a template such as `{{ request.json.to }}` for one record per value. If the template comes out empty for a request, the step fails and says so.
- **Set**, **Add to** (counts), **Push to list** and **Remove** change a field.
- Read it anywhere as `store.<name>[key].<field>`, including in Scriban conditions.
- **Shared with** decides whether other flows see it. **Forget after** forgets a key once it has been quiet for that long. Each time the step changes the key, the time starts again; reading it doesn't count.
- **Current values** on the card shows what is stored now; **Reset store** clears it. The [Stores page](/guides/stores) shows every store, and lets you change values by hand.

Example: count all requests in a store named `counts` with Key `all` and **Add to** `count` `1`, then reply `{{ store.counts.all.count }}`. To count messages per phone number, set Key to `{{ request.json.to }}`, then reply `{{ store.sms[request.json.to].count }}`. For one that starts at 1,000 and runs down, see [Mock a balance that runs down](/guides/example-balance-counter).

## Store transaction
Makes read-then-change safe when requests arrive at the same time.

1. Add **Store transaction** with **Begin** near the top of the branch. It locks the store and reads its current values fresh.
2. Steps after it read and change the store as usual; the changes are held.
3. Add another **Store transaction** with **Commit** to save the changes, or **Roll back** to undo them. If neither runs, the setting you chose at Begin applies: commit, roll back, or commit unless a step failed.

While a transaction is open, no other request can change the store, so a counter that is read, shown in the body and increased by one never skips or repeats a number.

## Transform JSON

Reshapes JSON from the request body, the response so far, or a Scriban template. JMESPath reshapes (`{ id: order.id, total: sum(order.items[].price) }`); JSONPath selects (`$.items[?(@.price > 10)]`), all matches as an array or only the first. The result becomes the response body, or only `vars.<name>`. A broken expression is caught when you save.

## Log

Writes a message you template into the step trace in History and the server log, at info, warning or error level. It doesn't change the response. Handy for seeing what a variable held at a point in the branch.
