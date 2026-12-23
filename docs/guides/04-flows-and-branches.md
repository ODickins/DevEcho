---
title: Flows and branches
group: Flows
---
# Flows and branches

A **flow** matches on two things only: the **method** and the **path**.

- Methods include GET, POST, PUT, PATCH, DELETE, HEAD, OPTIONS, the new **QUERY** method, and **ANY**.
- Paths can hold route values: `/api/orders/{id}` matches `/api/orders/42`, and templates read it as `request.route.id`. `{**rest}` catches the rest of a path.
- When several flows match, the one with the higher **priority** number wins. With the same priority, the path with fewer route values goes first, so `/orders/latest` beats `/orders/{id}`.


## Groups

**Groups** keep a long list of flows in order, for example one per service you mock. They only organise: a group never changes which flow answers, except that a flow answers only while both it and its group are on.

- **Put flows in a group.** Pick a group while editing a flow, or press **Select** on the Flows page, tick some flows and press **Move to group**. Both let you type a new group. A flow is in one group at a time.
- **Switch a group off** with the switch on its heading. All its flows stop answering, and each keeps its own switch for when the group comes back on. You can still Test and Debug them.
- **Export a group** from the ⋯ menu on its heading. The file remembers the group and whether it was on.
- **Rename** and **Delete** are in the same menu. Deleting a group keeps its flows, under **No group**.
- Groups start folded, so the page stays short. Click a heading to open or fold it. Groups you open stay open while you go in and out of flows, and fold again when you come back from another page. Flows in no group start in view. Search and the method filter look inside folded groups too, and searching for a group's name lists its flows.

Importing an OpenAPI spec offers to put its flows in a group named after the API.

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

Each branch runs a list of **processors** in order. The first is always **Response setup** (status and headers), which can't be removed. See [How processors work](/guides/processors-overview).

## Draft branches

A Proxy step with **Record replies** on adds real replies as **draft** branches, switched off. Open one, check it, and press **Keep** to switch it on.

## Earlier versions

We keep what a flow looked like before each change. See [Earlier versions of a flow](/guides/flow-versions).
