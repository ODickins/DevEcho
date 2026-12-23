---
title: Mock a balance that runs down
group: Usage examples
---
# Mock a balance that runs down

**What you want:** an API that gives you 1,000 credits, takes one for each call, tells you how many are left, and refuses once they're gone. A [store](/guides/stores) can hold the balance between requests, and the same steps make any kind of counter.

Your app calls `POST /lookups` and gets:

```
{ "status": "ok", "creditsUsed": 1, "creditsLeft": 999 }
```

The next call gets `998`, and so on. When none are left, it gets a `402`:

```
{ "errorMessage": "You have no credits left." }
```

## Build the flow

On **Flows**, press **New flow**. Give it a name, pick **POST** and enter `/lookups`.

**In the Catch-all branch**, which takes a credit and answers, press **Add processor** for each of these, in this order:

1. **Store transaction**:
   - **Do this**: **Begin a transaction**
   - **If still open at the end**: **Commit, unless the request failed**, so a call that fails costs nothing
2. **Stateful store**:
   - **Store name**: `balance`
   - **Key**: `main`
   - **Forget after**: **1 day**
   - **Do this**: two rows, in this order

| Action | Field | Value |
| --- | --- | --- |
| Set | `credits` | `{{ store.balance.main.credits ?? 1000 }}` |
| Add to | `credits` | `-1` |

3. **Scriban body**:

```
{ "status": "ok", "creditsUsed": 1, "creditsLeft": {{ store.balance.main.credits }} }
```

**Then add a branch** for when the balance is empty. It's checked before the Catch-all.

1. Open the branch list, where it says **Catch-all**, and press **Add branch**. Name it **No credits left** and add a **Scriban** condition: `{{ (store.balance.main.credits ?? 1000) <= 0 }}`.
2. In its Response setup, set the status to `402`.
3. Add a **Static body** with `{ "errorMessage": "You have no credits left." }`.

Press **Test** and send it a few times to watch the balance fall, then press **Create flow**. Test uses the real store, so those calls count.

## How it works

- **`?? 1000` means "or 1000 if there's nothing there".** The first call finds no balance, so Set stores 1000. Later calls find one, so Set puts back the same number. Then **Add to** takes 1 off.
- **The transaction** makes calls that arrive together wait their turn, so two calls never read the same balance and lose a credit.
- **Forget after** deletes the balance once it has been quiet for a day. The next call finds nothing, so it starts from 1000 again.

## When it resets

**Forget after** counts from when the balance goes quiet: each call that takes a credit starts the day again. So the balance resets once nobody has taken a credit for a day. Refused calls take nothing, so an empty balance comes back a day after its last credit was used. A balance that is used every day and never runs out doesn't reset.

For a fresh balance every day however busy it is, put the date in the **Key**:

```
{{ date.now | date.to_string '%F' }}
```

Read it the same way in the Set row, the body and the condition:

```
{{ store.balance[date.now | date.to_string '%F'].credits ?? 1000 }}
```

Each day has its own balance, starting at midnight UTC. **Forget after** then only tidies up the old ones.

## Change it to suit

| To | Do this |
| --- | --- |
| Give each API key its own balance | Set **Key** to `{{ request.headers["x-api-key"] }}`, and read `store.balance[request.headers["x-api-key"]].credits` |
| Charge by quantity | Set the **Add to** value to `-{{ request.json.quantity }}`, and the condition to `{{ (store.balance.main.credits ?? 1000) < request.json.quantity }}`. Use the quantity for `creditsUsed` in the body too |
| Show the balance | Add a `GET /balance` flow with the body `{ "credits": {{ store.balance.main.credits ?? 1000 }} }` |
| Top it up | Add a `POST /balance/top-up` flow with the same steps, but **Add to** `100` instead of `-1` |
| Count up from zero | Use one row, **Add to** `1`. A field that isn't there yet counts as 0 |

## Good to know

- **Try the empty answer without 1,000 calls.** On **Stores**, open `balance`, edit `main` and set `credits` to `1`. Delete the entry to start again.
- **The very last credit.** The branch is picked before the transaction begins. If several calls arrive at the same moment when one credit is left, more than one can get through and the balance goes below 0. Calls after that are refused as usual.
- **Other flows.** **Shared with** is **All flows** by default, so the balance and top-up flows see the same number.

See also [Stateful store and Store transaction](/guides/data), and [Stores](/guides/stores).
