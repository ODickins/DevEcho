---
title: Templates (Scriban)
group: Flows
---
# Templates (Scriban)

Most settings are [Scriban](https://github.com/scriban/scriban) templates: text with `{{ }}` blocks.

## What templates can read

| Name | What it holds |
| --- | --- |
| `request` | `method`, `path`, `query`, `route`, `headers`, `body`, `json`, `form`, `id`, `remote_ip` |
| `response` | the response so far: `status_code`, `headers`, `body`, `json` |
| `previous` | what the step before produced: `body`, `json`, `status_code` |
| `steps` | every earlier step's output, by position |
| `vars` | values saved by earlier steps (webhook replies, Set variables, Fake data…) |
| `store` | the stateful stores: `store.<name>[key].<field>` |
| `flow`, `branch` | the flow and branch names |

## Helpers

- `guid` makes a new id; `date.now` is the time.
- `to_json value` and `parse_json text` convert JSON.
- `remove_whitespace` takes out every space, tab and line break, and `trim` takes them off both ends: `{{ fake.phone.phone_number | remove_whitespace | to_json }}`. Both also work after `to_json`, inside the quotes it adds: `{{ to_json fake.phone.phone_number | remove_whitespace }}`.
- `hmac.sha256 text key` signs text with a key.
- `fake.name`, `fake.email`, `fake.uuid`, `fake.between 1 10`, `fake.pick ["a","b"]` make test data, and every Bogus generator is there as `fake.<group>.<kind>`, e.g. `fake.vehicle.vin` or `fake.phone.phone_number`.
- `store.set "name" key "field" value` writes to a store from any template.

The [template helper](/guides/template-helper) lists every function, with a description and an example.

## Examples

```
{
  "id": {{ request.route.id }},
  "customer": "{{ request.json.customer.name | string.upcase }}",
  "sentAt": "{{ date.now | date.to_string '%FT%T' }}"
}
```

Headers named with dashes are read with brackets: `request.headers["x-apikey"]`.
