---
title: Reusing steps with Call flow
group: Processors
---
# Reusing steps with Call flow

Many mocks start with the same steps: check an API key, look up a customer, or answer an error in one fixed shape. Put those steps in a flow of their own and add a **Call flow** step (under **Calls**) wherever you need them. Change the shared flow once and every flow that calls it changes with it.

## Make a shared flow

A shared flow is an ordinary flow. Give it a path nobody else uses, such as `POST /shared/check-key`, and as many branches as it needs:

| Branch | Runs when | Does |
| --- | --- | --- |
| No key | header `X-Api-Key` is missing | Response setup `401`, and a Scriban body with the error |
| Catch-all | everything else | Set variables: `customer` |

Switch it off if it should only answer through Call flow. A flow that is off, or in a group that is off, can still be called.

In the other flows, add **Call flow** below Response setup and pick it.

## What happens when it's called

The first branch of the called flow whose conditions pass runs with the request that came in. Then one of two things happens:

- **It answers.** If the branch writes a body, stops (as Auth check does when it fails) or sets a status of 400 or above, that answer goes out and the rest of our steps are skipped.
- **It hands back.** Otherwise we carry on with our next step and our own status code. Headers it set and values it saved in `vars` stay.

If none of its branches applies, we carry on too, and say so in History.

| Shared by both flows | The called flow's own |
| --- | --- |
| `request`, `response`, `vars`, tags, callbacks, and an open store transaction | `flow`, `branch` and `steps`, stores set to **This flow**, and counters such as those of Rate limit and Sequence |

So a Rate limit step in a shared flow counts the calls of every flow that uses it together. Idempotency key is the exception: it keeps answers apart per calling flow.

## Pass values in

**Values to pass** sets `vars` before the flow runs. Each value is a Scriban expression, without the double braces:

| Name | Value |
| --- | --- |
| `problem` | `"No order " + request.route.id` |

A shared error flow can then answer `{ "errorMessage": {{ to_json vars.problem }} }`.

Turn on **Keep our status code** to use one error body with many codes: the status in the called flow's Response setup is ignored, so it goes out with the `404` or `409` set here. The status alone no longer ends the request then, but a body still does.

## Where to see it

- **History** and **Test** list the called flow's steps under the step that called it, numbered 2.1, 2.2 and so on.
- **Debug** steps into the called flow. You can set breakpoints on its steps once it has been called.
- The **Flows** page marks shared flows with **Called by**, and the editor of one lists the flows that call it.

## Rules

- A flow can't call itself, or a flow that leads back to it. Calls go up to 5 flows deep, and one request can make up to 50.
- A branch still has one body. A flow that writes one can't be called after a body step, only before it.
- Renaming a flow or changing its path keeps the link.
- A flow that others call can't be deleted until the Call flow steps are gone, or you delete the callers with it.
- **Export** adds the flows your selection calls, so the file works on its own. It names them by method and path. On import, a flow in the same file goes first, then one you already have (in the group you import into, if you picked one). A flow whose call leads nowhere isn't imported, and we say why.
