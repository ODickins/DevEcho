---
title: Earlier versions of a flow
group: Flows
---
# Earlier versions of a flow

Each time a flow changes, we keep what it looked like before. You can see what changed since, and go back.

Open a flow, press **⋯** and pick **Earlier versions**.

- **The list** has the newest first. Each entry says what replaced it (a save, an import, a seed file or a restore), when, and what that touched.
- **Pick one** to see what changed from that version to the flow as it is now. **Compare it with** lets you pick another version instead.
- **Restore this version** saves the flow as it was. The flow as it is now is kept as a version too, so you can undo it the same way. We run the same checks as for any save, and tell you when a version doesn't pass them any more.

## What makes a version

Saving in the editor, importing or seeding over a flow, and restoring. A save that changes nothing makes none.

A flow's **on/off switch** and its **group** aren't part of its versions. Flipping them makes no version, and restoring leaves them as they are.

Draft branches a Proxy step records don't make a version each. They're part of the flow the next time it's saved.

Versions stay on this server. Export, Duplicate and seed files hold only the flow as it is now, and deleting a flow deletes its versions.

## How many we keep

The last **50** versions of each flow, or 20 MB of them, whichever comes first. Change that with `DevEcho__MaxFlowVersions` and `DevEcho__MaxFlowVersionBytes` (see [Running DevEcho](/guides/running)). A new limit applies to each flow the next time it's saved. `0` switches versions off, and removes all of them at the next start.

## Passwords

Passwords and shared secrets stay encrypted in versions, and restoring brings back the one that was used then. Comparing only says that one changed. It never shows either.

A secret typed anywhere else, such as a token in a body, or in a header not marked [secret](/guides/calls), is kept and shown as you typed it. If you took one out of a flow, its earlier versions still have it: delete them from the **⋯** menu next to **Restore this version**. Change a secret that leaked as well: the database file can hold traces of deleted data until that space is used again.
