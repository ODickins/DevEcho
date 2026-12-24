---
title: Flows and branches
group: Flows
---
# Flows and branches

A **flow** matches on two things only: the **method** and the **path**.

- Methods include GET, POST, PUT, PATCH, DELETE, HEAD, OPTIONS, the new **QUERY** method, and **ANY**.
- Paths can hold route values: `/api/orders/{id}` matches `/api/orders/42`, and templates read it as `request.route.id`. `{**rest}` catches the rest of a path.
- When several flows match, the one with the higher **priority** number wins. With the same priority, the path with fewer route values goes first, so `/orders/latest` beats `/orders/{id}`.
- A request can ask for one flow or one group with a header, whatever else matches (see below).

## Groups

**Groups** keep a long list of flows in order, for example one per service you mock. They only organise: a group never changes which flow answers, except that a flow answers only while both it and its group are on, and that a request can ask for one group.

- **Put flows in a group.** Pick a group while editing a flow, or press **Select** on the Flows page, tick some flows and press **Move to group**. Both let you type a new group. A flow is in one group at a time.
- **Switch a group off** with the switch on its heading. All its flows stop answering, and each keeps its own switch for when the group comes back on. You can still Test and Debug them.
- **Export a group** from the ⋯ menu on its heading. The file remembers the group and whether it was on.
- **Rename** and **Delete** are in the same menu. Deleting a group keeps its flows, under **No group**.
- Groups start folded, so the page stays short. Click a heading to open or fold it. Groups you open stay open while you go in and out of flows, and fold again when you come back from another page. Flows in no group start in view. Search and the method filter look inside folded groups too, and searching for a group's name lists its flows.

Importing an OpenAPI spec offers to put its flows in a group named after the API. To copy a group, export it and import the file into a new one.

## Ask for a flow or a group

When several flows match the same request, a header says which one you mean:

| Header | Who can answer |
| --- | --- |
| `X-DevEcho-Group-Name: Payments` | Only flows in that group. Priority still decides between them. The case doesn't matter. |
| `X-DevEcho-Flow-Id: 0198...` | Only that flow. Copy its id from the ⋯ menu on the flow's page. |

So two groups can mock the same route in different ways, and each test run or app picks its own:

```powershell
Invoke-RestMethod http://localhost:5080/api/orders/42 -Headers @{ "X-DevEcho-Group-Name" = "Orders are down" }
```

- **We never fall back to another flow.** If the flow or group doesn't exist, is switched off, or doesn't match the request's method, path and conditions, the answer is a 404 that says which. The reason is in `message` in the body and in the `X-DevEcho-Error` header.
- **With both headers**, the flow id decides and the group is ignored.
- **Names with other letters**, such as `Zahlungen für Köln`, can be percent-encoded: `Zahlungen%20f%C3%BCr%20K%C3%B6ln`.
- **Call flow** steps still run the flow they point to, in any group.
- **From a browser on another origin**, the CORS step has to allow the header, as it does with **Allowed headers** set to `*`. The browser's preflight request can't carry the header itself, so the first matching flow with a CORS step answers that.
- Proxy and Record and replay steps don't send these headers on.

Imported flows get new ids, so group names are the better choice in anything you share or run in CI.

## Branches

Inside a flow, **branches** decide what to send. They are checked from the top, and the first enabled branch whose conditions all pass wins. Pick a branch from the dropdown to edit it; the arrows move it up or down.

Every flow ends with a **Catch-all** branch. It can't be deleted, moved or given conditions, and answers everything the branches above it didn't. Switch it off to let unmatched requests fall through to other flows.

## Conditions

A condition tests one part of the request:

| Source | Example key |
| --- | --- |
| Header | `X-ApiKey` |
| Query | `page` |
| Route value | `id` |
| JSON body | `order.items[0].id` |
| Form field | `username` |
| Raw body | |
| Scriban | an expression that must be true, e.g. `store.sms[request.json.to].count < 3` |

Operators are equals, does not equal, contains, starts with, matches regex, exists and is missing.

## Processors

Each branch runs a list of **processors** in order. The first is always **Response setup** (status and headers), which can't be removed. Right-click a processor to switch it off, move it or delete it. See [How processors work](/guides/processors-overview).

## Draft branches

A Proxy step with **Record replies** on adds real replies as **draft** branches, switched off. Open one, check it, and press **Keep** to switch it on.

## Earlier versions

We keep what a flow looked like before each change. See [Earlier versions of a flow](/guides/flow-versions).
