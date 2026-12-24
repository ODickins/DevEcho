---
title: Stores
group: Getting started
---
# Stores

The **Stores** page shows what your flows remember between requests: everything a [Stateful store](/guides/data) step, a Record and replay step or `store.set` in a template has kept. Look through it to see what a flow saved, or change it to put a mock in the state you want to test.

## Look through a store

Stores are listed by name, each with who it's shared with and how many entries it has. A store shared with **All flows** and a store of the same name that belongs to one flow are two separate stores; that flow reads its own.

Each entry has a key and a value, which is a JSON object of fields. Search looks in both. With **Live** on, the page follows changes as requests come in.

## Change what's stored

- **Add entry** adds a key to a store. Type a new store name to make a new store.
- **Edit** shows the whole value as JSON. Saving replaces it, so a field you take out is gone. The next request that reads the store sees the new value.
- **Forget it** sets when the entry expires. **Keep as it is** leaves the expiry alone. If a [Stateful store](/guides/data) step changes the entry later, its own **Forget after** starts from then.
- The bin deletes one entry. **Clear store** deletes all of them.

If a request changed an entry while you had it open, we don't save over it. We tell you, and you choose: load the value that's there now, or save yours anyway.

## Open transactions

While a request has a [Store transaction](/guides/data) open, nothing else can change the stores, and that includes you. Your change waits up to 10 seconds for the transaction to finish. A debug run paused inside a transaction holds it for up to a minute, so finish the run or try again in a moment.

## From a script or a test

Set up a record before a test and clear it afterwards:

```
$entry = @{ storeName = 'orders'; key = '42'; data = @{ status = 'paid' } } | ConvertTo-Json
Invoke-RestMethod -Method Put http://localhost:5080/admin/api/stores/entry -ContentType application/json -Body $entry

Invoke-RestMethod 'http://localhost:5080/admin/api/stores?name=orders'
Invoke-RestMethod -Method Delete 'http://localhost:5080/admin/api/stores?name=orders'
```

| Request | What it does |
| --- | --- |
| `GET /admin/api/stores/overview` | Every store, with its entry count |
| `GET /admin/api/stores/entries?scope=*&name=orders` | One page of entries; `search`, `page`, `take` and `afterKey` are optional |
| `GET /admin/api/stores/entry?scope=*&name=orders&key=42` | One entry, with its value as text in `json` |
| `POST /admin/api/stores/entry` | Adds an entry; `409` when the key is there already |
| `PUT /admin/api/stores/entry` | Adds or replaces an entry. Send `ifUpdatedAt` to get `409` instead of saving over a newer change |
| `DELETE /admin/api/stores/entry?scope=*&name=orders&key=42` | Deletes one entry |
| `DELETE /admin/api/stores?scope=*&name=orders` | Clears that one store. Without `scope`, clears the name in every scope; without either, every store |

`scope` is `*` for a store shared with all flows (the default when you add one), or a flow's id. `forgetAfter` takes a time such as `01:00:00`; empty means never. Changes answer `423 Locked` when a transaction stayed open too long.

## Keep in mind

Anyone who can open this admin UI can read and change what's stored, so don't let flows store real passwords or tokens. We listen on your own machine only by default.
