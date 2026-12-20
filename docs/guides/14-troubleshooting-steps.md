---
title: A step didn't do what I expected
group: Troubleshooting
---
# A step didn't do what I expected

1. Open the request on **History** and read **How we handled it**. Each step shows what it did and the response it left.
2. Open the flow and press **Debug** with the same request. Step through and watch `vars`, `response` and `store` change.
3. Use **Edit state** to try a different value without changing the flow.

Common causes:

- **A template prints nothing.** Names are case sensitive, and header names are lowercase: `request.headers["x-apikey"]`.
- **`vars.something` is empty.** The step that saves it must come earlier in the branch, and its **Save result as** must match.
- **A webhook fails in Debug only.** **Fake outside calls** is on; switch it off to make real calls.
- **The store doesn't change.** A transaction that rolls back undoes its changes; check the **Store transaction** line in the trace.
- **Can't add a second body writer.** A branch has one; remove the current one first.
