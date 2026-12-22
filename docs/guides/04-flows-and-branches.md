---
title: Flows and branches
group: Flows
---
# Flows and branches

A **flow** matches on two things only: the **method** and the **path**.

- Methods include GET, POST, PUT, PATCH, DELETE, HEAD, OPTIONS, the new **QUERY** method, and **ANY**.
- Paths can hold route values: `/api/orders/{id}` matches `/api/orders/42`, and templates read it as `request.route.id`. `{**rest}` catches the rest of a path.
- When several flows match, the one with the higher **priority** number wins. With the same priority, the path with fewer route values goes first, so `/orders/latest` beats `/orders/{id}`.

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
