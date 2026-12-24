---
title: My request got a 404
group: Troubleshooting
---
# My request got a 404

A 404 whose body echoes your request means **no flow matched**. Check:

- **Method.** A GET flow doesn't answer a POST. Use ANY to answer every method.
- **Path.** Paths match the whole path. `/api/orders` does not match `/api/orders/42`; use `/api/orders/{id}`.
- **The flow is switched on**, and so is the branch you expect.
- **Conditions.** If every branch has conditions and the Catch-all is off, an unmatched request falls through to other flows and finally to the 404.
- **Headers that ask for a flow or a group.** With `X-DevEcho-Flow-Id` or `X-DevEcho-Group-Name`, only that flow or group can answer, and `message` in the body says why it didn't.

On History, filter by **No flow matched** to see these requests. Press **+** beside one to [make a flow from it](/guides/first-flow), or **Test** the flow with the same request to see which branch would answer.
